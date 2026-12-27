using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace Watchmates;

using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Authentication;

record Settings(bool Host, IPAddress Address, string Identity, string Key, int Port=47381)
{
    public X509Certificate2 LoadCertificate()
    {
        var cert=X509CertificateLoader.LoadPkcs12(Convert.FromBase64String(Identity),Key,
            X509KeyStorageFlags.UserKeySet);
        if (!cert.HasPrivateKey || cert.NotAfter.ToUniversalTime()<=DateTime.UtcNow)
        {
            cert.Dispose();
            throw new InvalidDataException("Generate a fresh host invite.");
        }
        return cert;
    }
}
record Order(string Kind,long Person=0,int X=0,int Y=0,int Mode=0,string? Def=null,float Angle=0);
record Packet(string Layout,int[] Before,int[] Now,Order[] Orders);
partial class Link(Settings cfg, Action<string> log)
{
    readonly TaskCompletionSource<Packet> ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string? Error=>failure;
    bool relayed=false;
    public const int MaxPlayers = 8;
    readonly CancellationTokenSource stop = new();
    sealed class Peer
    {
        public readonly Queue<Order> Orders = new();
        public bool Joined;
        public volatile bool Closed;
    }
    record Exchange(Peer Peer,Packet Packet,TaskCompletionSource<Packet> Reply);
    readonly ConcurrentQueue<Exchange> pending = new();
    readonly ConcurrentQueue<string> notices = new();
    readonly List<Peer> members = new();
    readonly SemaphoreSlim handshakes = new(12);
    readonly SemaphoreSlim seats = new(MaxPlayers-1);
    SslStreamCertificateContext? serverIdentity;
    string? layout;
    int[]? baseline;
    volatile string? failure;
    public bool Host => cfg.Host;
    public int Players => 1 + members.Count(p => p.Joined && !p.Closed);
    public void Close() => stop.Cancel();
    public void FlushLog()
    {
        while(notices.TryDequeue(out var note)) log(note);
    }

    public void Submit(Order order) => Broadcast(order,null);
    void Broadcast(Order order,Peer? source)
    {
        foreach (var p in members)
            if (p != source && p.Joined && !p.Closed)
            {
                if (p.Orders.Count >= 256) { p.Closed=true; continue; }
                p.Orders.Enqueue(order);
            }
    }
    public void Tick(string current, Func<int[]> capture, Action<int,int> write, Func<Order,bool> apply)
    {
        while (notices.TryDequeue(out var text)) log(text);
        if (failure != null) throw new IOException(failure);
        if (layout == null)
        {
            layout = current;
            var initial = capture();
            baseline = initial;
            var first=new Packet(current,initial,initial,[]);
            ready.TrySetResult(first);
            if(!relayed) Begin();
            log(relayed ? "Lobby ready for orders." : cfg.Host ? "Starting direct host." : "Connecting to host.");
        }
        if (layout != current) throw new InvalidOperationException("Crew or schedule list changed.");
        members.RemoveAll(p=>p.Closed);
        for (int n=0;n<MaxPlayers && pending.TryDequeue(out var call);n++)
        {
            var peer = call.Peer;
            if (peer.Closed) { call.Reply.TrySetCanceled(); continue; }
            var p = call.Packet;
            var local = capture();
            if (p.Layout != layout || p.Now.Length != local.Length || p.Before.Length != local.Length)
            {
                call.Reply.TrySetException(new InvalidDataException("Different crew, schedules or build."));
                continue;
            }
            if (!peer.Joined)
            {
                peer.Joined=true;
                members.Add(peer);
                log(Host ? $"Players connected: {Players}/{MaxPlayers}" : "Connected to host.");
            }
            for (int i=0;i<local.Length;i++)
            {
                int previous = Host ? p.Before[i] : baseline![i];
                if (local[i] != p.Now[i] && (Host ? local[i] == previous : previous != p.Now[i]))
                    write(i,p.Now[i]);
            }
            foreach (var order in p.Orders)
                if (apply(order) && Host) Broadcast(order,peer);
            var now = capture();
            baseline = now;
            var events = peer.Orders.Take(32).ToArray();
            foreach(var _ in events) peer.Orders.Dequeue();
            call.Reply.TrySetResult(new(current,Host ? now : p.Now,now,events));
        }
    }

    async Task Run()
    {
        var ct = stop.Token;
        try
        {
            if (!Host)
            {
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(16));
                while (!ct.IsCancellationRequested)
                {
                    using var client = new TcpClient(AddressFamily.InterNetwork);
                    try { await client.ConnectAsync(cfg.Address,cfg.Port,deadline.Token); }
                    catch(SocketException) { await Task.Delay(500,deadline.Token); continue; }
                    await Session(client,ct);
                    return;
                }
                return;
            }
            using var cert = cfg.LoadCertificate();
            serverIdentity=SslStreamCertificateContext.Create(cert,null,offline:true);
            using var server = new TcpListener(cfg.Address,cfg.Port);
            server.Start(MaxPlayers);
            fingerprint=cert.GetCertHash(HashAlgorithmName.SHA256);
            LanCode=ManualCode(cfg.Address);
            mapping=Map(ct);
            if(router!=null) AppDomain.CurrentDomain.ProcessExit+=OnExit;
            notices.Enqueue($"Listening on {cfg.Address}:{cfg.Port}");
            while (true)
            {
                var client = await server.AcceptTcpClientAsync(ct);
                if (!handshakes.Wait(0)) { client.Dispose(); continue; }
                _ = Serve(client,ct);
            }
        }
        catch(Exception ex) when(!ct.IsCancellationRequested) { failure = ex.GetBaseException().Message; stop.Cancel(); }
        catch(Exception) when(ct.IsCancellationRequested) {}
        finally
        {
            if(mapping!=null) await mapping;
            AppDomain.CurrentDomain.ProcessExit-=OnExit;
        }
    }
    async Task Serve(TcpClient client,CancellationToken ct)
    {
        try { using(client) await Session(client,ct); }
        catch(Exception ex) { notices.Enqueue($"Peer disconnected: {ex.GetBaseException().Message}"); }
        finally { handshakes.Release(); }
    }
    async Task Session(TcpClient client,CancellationToken ct)
    {
        client.NoDelay=true;
        using var stream = new SslStream(client.GetStream());
        using var auth=CancellationTokenSource.CreateLinkedTokenSource(ct);
        auth.CancelAfter(TimeSpan.FromSeconds(8));
        var secret=Convert.FromHexString(cfg.Key);
        if (Host)
        {
            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                ServerCertificateContext=serverIdentity,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13
            },auth.Token);
            var supplied=new byte[secret.Length];
            await stream.ReadExactlyAsync(supplied,auth.Token);
            if (!CryptographicOperations.FixedTimeEquals(secret,supplied))
                throw new AuthenticationException("Wrong invite.");
            if (!seats.Wait(0))
            {
                await stream.WriteAsync(new byte[]{0},auth.Token);
                throw new IOException("Session full.");
            }
            try { await stream.WriteAsync(new byte[]{1},auth.Token); }
            catch { seats.Release(); throw; }
        }
        else
        {
            var pin=Convert.FromHexString(cfg.Identity);
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                TargetHost="Watchmates",EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                RemoteCertificateValidationCallback=(_,cert,_,_)=>cert!=null &&
                    CryptographicOperations.FixedTimeEquals(pin,cert.GetCertHash(HashAlgorithmName.SHA256))
            },auth.Token);
            await stream.WriteAsync(secret,auth.Token);
            var ack=new byte[1];
            await stream.ReadExactlyAsync(ack,auth.Token);
            if(ack[0]!=1) throw new IOException("Session full.");
        }
        Interlocked.Increment(ref connected);
        var peer = new Peer();
        try
        {
            // Keep the connection alive while either player chooses a save.
            var flag=new byte[1];
            while(true)
            {
                using var pulse=CancellationTokenSource.CreateLinkedTokenSource(ct);
                pulse.CancelAfter(TimeSpan.FromSeconds(12));
                bool loaded=ready.Task.IsCompletedSuccessfully;
                flag[0]=loaded?(byte)1:(byte)0;
                await stream.WriteAsync(flag,pulse.Token);
                await stream.ReadExactlyAsync(flag,pulse.Token);
                if(loaded && flag[0]==1) break;
                await Task.Delay(200,ct);
            }
            var outgoing=await ready.Task.WaitAsync(ct);
            while (!ct.IsCancellationRequested && !peer.Closed)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                var token = timeout.Token;
                if (!Host) await Send(stream,outgoing,token);
                var header = new byte[4];
                await stream.ReadExactlyAsync(header,token);
                int size = BinaryPrimitives.ReadInt32BigEndian(header);
                if (size is <= 0 or > 131072) throw new InvalidDataException("Invalid packet size.");
                var data = new byte[size];
                await stream.ReadExactlyAsync(data,token);
                var incoming = JsonSerializer.Deserialize<Packet>(data);
                if (incoming?.Now == null || incoming.Before == null ||
                    incoming.Orders == null || incoming.Orders.Length>32 || incoming.Orders.Any(o=>o==null))
                    throw new InvalidDataException("Invalid session or packet.");
                var reply = new TaskCompletionSource<Packet>(TaskCreationOptions.RunContinuationsAsynchronously);
                pending.Enqueue(new(peer,incoming,reply));
                outgoing = await reply.Task.WaitAsync(token);
                if (Host) await Send(stream,outgoing,token);
            }
        }
        finally { Interlocked.Decrement(ref connected); peer.Closed=true; if(Host) seats.Release(); }
    }
    static async Task Send(Stream stream,Packet p,CancellationToken token)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(p);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header,data.Length);
        await stream.WriteAsync(header,token);
        await stream.WriteAsync(data,token);
    }
}








