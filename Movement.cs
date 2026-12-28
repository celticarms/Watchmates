using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Watchmates;

// Pose and helm readback share a tick. Input still uses the reliable channel.
internal record Pose(long Sequence,float X,float Y,float Vx,float Vy,float Spin,ItemPose[] People,
    float Throttle,long OperatorId,bool InPosition,bool HelmAssigned);

partial class Link
{
    const int PoseHeader=50, PoseEnvelope=32, PoseStride=16, MaxActors=69;
    readonly ConcurrentDictionary<long,Route> routes=new();
    UdpClient? socket;
    Pose? newest;
    long arrival;
    internal long MotionPackets;
    internal volatile bool MotionEnabled=true;
    internal bool UdpActive=>MotionPackets>0 && Environment.TickCount64-Volatile.Read(ref arrival)<500;
    internal Pose? TakePose()=>Interlocked.Exchange(ref newest,null);

    internal sealed class Route(byte[] ticket)
    {
        public readonly long Id=BinaryPrimitives.ReadInt64LittleEndian(ticket);
        public volatile IPEndPoint? Destination;
        public long LastAck, LastHello, Echo, Sent;
        long read,write;
        int busy;

        // Fresh random key per authenticated TLS session. Disjoint nonce spaces
        // for the two directions. Authenticate the route id and packet counter.
        internal byte[] Seal(bool hello,ReadOnlySpan<byte> body)
        {
            var data=new byte[32+body.Length];
            BinaryPrimitives.WriteInt64LittleEndian(data,Id);
            long seq=Interlocked.Increment(ref write);
            BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(8),hello?-seq:seq);
            using var aes=new AesGcm(ticket.AsSpan(8),16);
            aes.Encrypt(data.AsSpan(4,12),body,data.AsSpan(16,body.Length),data.AsSpan(16+body.Length),data.AsSpan(0,16));
            return data;
        }
        internal bool Open(bool hello,byte[] data,Span<byte> body)
        {
            if(data.Length!=32+body.Length || BinaryPrimitives.ReadInt64LittleEndian(data)!=Id)return false;
            long n=BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(8));
            long seq=hello?-n:n;
            if(seq<=read)return false;
            using var aes=new AesGcm(ticket.AsSpan(8),16);
            try{aes.Decrypt(data.AsSpan(4,12),data.AsSpan(16,body.Length),data.AsSpan(16+body.Length),body,data.AsSpan(0,16));}
            catch(CryptographicException){return false;}
            read=seq;
            return true;
        }
        public bool Offer(UdpClient udp,WorldState w,long now)
        {
            var ep=Destination;
            if(ep==null || now-Volatile.Read(ref LastHello)>1500 || w.Actors is not {} people || people.Length>MaxActors)return false;
            if(Interlocked.Exchange(ref busy,1)==0){
                using var bytes=new MemoryStream(PoseHeader+PoseStride*people.Length);
                using var b=new BinaryWriter(bytes);
                b.Write(w.Sequence);b.Write(w.X);b.Write(w.Y);b.Write(w.Vx);b.Write(w.Vy);b.Write(w.Spin);
                b.Write(Volatile.Read(ref Echo));
                b.Write(w.Throttle);b.Write(w.OperatorId);b.Write(w.InPosition);b.Write(w.HelmAssigned);
                foreach(var a in people){b.Write(a.Id);b.Write(a.X);b.Write(a.Y);}
                Volatile.Write(ref Sent,w.Sequence);
                _=Send(udp,ep,Seal(false,bytes.ToArray()));
            }
            return Volatile.Read(ref LastAck)>0 && now-Volatile.Read(ref LastAck)<750;
        }
        async Task Send(UdpClient udp,IPEndPoint ep,byte[] data)
        {
            try{await udp.SendAsync(data,data.Length,ep);}
            catch(Exception e) when(e is SocketException or ObjectDisposedException){Volatile.Write(ref LastAck,0);}
            finally{Volatile.Write(ref busy,0);}
        }
    }

    void ListenMotion(CancellationToken ct)
    {
        if(!Persistent || !MotionEnabled || !AesGcm.IsSupported)return;
        try{
            socket=new UdpClient(new IPEndPoint(cfg.Address,cfg.Port));
            _=Registrations(socket,ct);
        }catch(SocketException){notices.Enqueue("UDP unavailable. Using reliable motion.");}
    }
    async Task Registrations(UdpClient udp,CancellationToken ct)
    {
        var body=new byte[16];
        try{
            while(!ct.IsCancellationRequested){
                var msg=await udp.ReceiveAsync(ct);
                if(msg.Buffer.Length!=48 || !routes.TryGetValue(BinaryPrimitives.ReadInt64LittleEndian(msg.Buffer),out var route)
                    || !route.Open(true,msg.Buffer,body))continue;
                var ack=BinaryPrimitives.ReadInt64LittleEndian(body);
                long now=Environment.TickCount64;
                Volatile.Write(ref route.Echo,BinaryPrimitives.ReadInt64LittleEndian(body.AsSpan(8)));
                Volatile.Write(ref route.LastHello,now);
                var sent=Volatile.Read(ref route.Sent);
                if(ack>0 && ack<=sent && sent-ack<16)Volatile.Write(ref route.LastAck,now);
                route.Destination=msg.RemoteEndPoint;
            }
        }catch(Exception e) when(e is SocketException or ObjectDisposedException or OperationCanceledException){}
    }

    internal int MotionPing;
    async Task GuestMotion(Route route,CancellationToken ct)
    {
        try{
            using var udp=new UdpClient(AddressFamily.InterNetwork);
            udp.Connect(cfg.Address,cfg.Port);
            long last=0,echo=0;
            async Task Register(){
                var hello=new byte[16];
                while(!ct.IsCancellationRequested){
                    BinaryPrimitives.WriteInt64LittleEndian(hello,Volatile.Read(ref last));
                    BinaryPrimitives.WriteInt64LittleEndian(hello.AsSpan(8),System.Diagnostics.Stopwatch.GetTimestamp());
                    await udp.SendAsync(route.Seal(true,hello),ct);
                    await Task.Delay(250,ct);
                }
            }
            var registration=Register();
            while(!ct.IsCancellationRequested){
                var pendingRead=udp.ReceiveAsync(ct).AsTask();
                if(await Task.WhenAny(pendingRead,registration)==registration){await registration;return;}
                var data=(await pendingRead).Buffer;
                int payload=data.Length-PoseEnvelope-PoseHeader;
                if(!MotionEnabled || payload<0 || payload>MaxActors*PoseStride || payload%PoseStride!=0)continue;
                var body=new byte[data.Length-PoseEnvelope];
                if(!route.Open(false,data,body))continue;
                using var r=new BinaryReader(new MemoryStream(body));
                long seq=r.ReadInt64();
                float x=r.ReadSingle(),y=r.ReadSingle(),vx=r.ReadSingle(),vy=r.ReadSingle(),spin=r.ReadSingle();
                long stamp=r.ReadInt64();
                if(seq<=last || !float.IsFinite(x+y+vx+vy+spin) || Math.Abs(vx)>1000 || Math.Abs(vy)>1000)continue;
                float throttle=r.ReadSingle();
                long driver=r.ReadInt64();
                bool inPosition=r.ReadBoolean(),assigned=r.ReadBoolean();
                if(!float.IsFinite(throttle))continue;
                var people=new ItemPose[payload/PoseStride];
                for(int i=0;i<people.Length;i++)people[i]=new(r.ReadInt64(),r.ReadSingle(),r.ReadSingle());
                if(people.Any(p=>!float.IsFinite(p.X+p.Y)))continue;
                if(stamp>echo){
                    echo=stamp;
                    Volatile.Write(ref MotionPing,(int)Math.Round(System.Diagnostics.Stopwatch.GetElapsedTime(stamp).TotalMilliseconds));
                }
                Volatile.Write(ref last,seq);
                Volatile.Write(ref arrival,Environment.TickCount64);
                Interlocked.Exchange(ref newest,new Pose(seq,x,y,vx,vy,spin,people,throttle,driver,inPosition,assigned));
                Interlocked.Increment(ref MotionPackets);
            }
        }catch(Exception e) when(e is SocketException or ObjectDisposedException or OperationCanceledException){
            if(!ct.IsCancellationRequested)notices.Enqueue("UDP unavailable. Using reliable motion.");
        }
    }

    async Task WithMotion(SslStream stream,Peer peer,Packet initial,CancellationToken ct)
    {
        using var life=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ticket=new byte[40];
        Task? guest=null;
        try{
            using var handshake=CancellationTokenSource.CreateLinkedTokenSource(ct);
            handshake.CancelAfter(TimeSpan.FromSeconds(15));
            if(Host){
                if(socket!=null){
                    RandomNumberGenerator.Fill(ticket);
                    var route=new Route(ticket);
                    if(routes.TryAdd(route.Id,route))peer.Motion=route;
                    else Array.Clear(ticket);
                }
                await stream.WriteAsync(ticket,handshake.Token);
            }else{
                await stream.ReadExactlyAsync(ticket,handshake.Token);
                if(MotionEnabled && AesGcm.IsSupported && ticket.Any(x=>x!=0))guest=GuestMotion(new Route(ticket),life.Token);
            }
            await StreamWorld(stream,peer,initial,ct);
        }finally{
            life.Cancel();
            if(peer.Motion is {} route)routes.TryRemove(route.Id,out _);
            if(guest!=null)await guest;
        }
    }
}
