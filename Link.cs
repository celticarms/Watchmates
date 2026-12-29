using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Threading.Channels;
using System.IO.Compression;
using System.Buffers;

namespace Watchmates;

using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Authentication;

record Settings(bool Host, IPAddress Address, string Identity, string Key, int Port=47381, bool Dedicated=false,
    string? Profile=null,string? Registry=null)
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
record TradeLine(string Item,int Count);
record Deal(long Port,long Ship,long Buying,long Selling,TradeLine[] Lines);
record Market(long Port,TradeLine[] Lines);
record Order(string Kind,long Person=0,int X=0,int Y=0,int Mode=0,string? Def=null,float Angle=0,long Target=0,long Source=0,Deal? Trade=null,long Space=0);
record WorkerState(long Id,float X,float Y,float Health,float Food,float Rest=0,
    long Grid=0,bool Wet=false,bool Submerged=false,float Air=0,long Bed=0,long[]? ActiveGear=null);
record StockState(long Id,string Def,int Count,long Container,float X=0,float Y=0,float? TankUsed=null,bool InHand=false);
record Flood(long Id,byte[] Data);
record FireCell(long Grid,int X,int Y,byte Fire,byte Fuel);
record HarvestWork(long Id,float Done);
record Impact(long Id,float Damage);
record Actor(long Id,float X,float Y,float Health,bool Alive,string Task,bool Right,int? State=null);
record Part(long Id,string Def,int X,int Y,float Angle,float Sx,float Sy);
record ItemPose(long Id,float X,float Y);
record CraftRow(int Id,int Recipe,int Count,int Mode,bool Active,int Start,bool Missing);
record BenchState(long Id,CraftRow[] Rows,float Progress,int? Current);
record Simulation(Part[] Parts,string Missions,ItemPose[]? Poses=null,BenchState[]? Benches=null,
    float? CargoOriginX=null,float? CargoOriginY=null);
// Keep the largest field at a stable offset as IDs, damage and revision change.
record Authority(long Revision,long[] Loose,string Objects,Impact[] Damage,
    [property:System.Text.Json.Serialization.JsonPropertyOrder(-1)] Flood[] Water,Simulation? Sim=null,long[]? Deposits=null,FireCell[]? Fires=null,HarvestWork[]? Work=null);
record BuildState(long Id,string Def,int X,int Y,float Work,float Angle=0,float Sx=1,float Sy=1);
record DockCable(int State,float Head,int X,int Y,float EndX,float EndY,float Length,float Max,
    float Target,bool HasTarget,bool AtTarget);
record WorldState(long Sequence,double Time,float X,float Y,float Vx,float Vy,float Spin,
    float Throttle,float Ballast,float Target,bool? Locked,WorkerState[] Crew,
    StockState[]? Stock=null, BuildState[]? Builds=null,Authority? State=null,Actor[]? Actors=null,
    long OperatorId=0,bool InPosition=false,bool HelmAssigned=false,DockCable? Left=null,DockCable? Right=null,int? Balance=null,Market? Shop=null,SailorSpawn[]? Sailors=null);
record SailorPreview(long Roll,string Name,string[] Traits,int[] Skills);
record SailorSpawn(long Id,int X,int Y,string Persona,StockState[] Outfit);
record SailorDraft(SailorPreview Preview,Func<string,SailorSpawn?> Create);
record Packet(string Layout,int[] Before,int[] Now,Order[] Orders,int? ServerSpeed=null,WorldState? World=null,long Character=0,long[]? Choices=null,bool CanCreate=false,SailorPreview? Preview=null,string? CreationError=null);
partial class Link(Settings cfg, Action<string> log)
{
    internal bool Persistent;
    readonly CrewRegistry registry=new(cfg.Host?cfg.Registry:null);
    internal SailorPreview? Preview {get;private set;}
    internal bool CanCreate {get;private set;}
    internal string? CreationError {get;private set;}
    internal long[] Choices {get;private set;}=[];
    internal long Character { get; private set; }
    long lastPingAt;
    int ping;
    internal long PingStamp=>Volatile.Read(ref lastPingAt);
    internal int? PingMs => PingStamp!=0 && Environment.TickCount64-PingStamp<3000 ? Volatile.Read(ref ping) : null;
    internal volatile bool RefreshRequired;
    internal volatile byte[]? Download;
    internal volatile bool Streaming;
    internal bool HasIncoming=>!pending.IsEmpty;
    internal Link Reconnect() { Close(); return Start(cfg,null,log); }
    internal readonly ConcurrentQueue<TaskCompletionSource<byte[]>> requests=new();
    int joining;
    internal bool OfflineOwner(long worker)=>worker>0 && !registry.Free(worker) &&
        !members.Any(p=>p.Joined && !p.Closed && p.Worker==worker);
    internal bool Joining=>Volatile.Read(ref joining)>0;
    const int MaxSave=32*1024*1024;
    async Task Bootstrap(Stream stream,CancellationToken ct)
    {
        var header=new byte[4];
        if(Host){
            byte[] bytes=[];
            if(Persistent){
                var request=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                requests.Enqueue(request);
                bytes=await request.Task.WaitAsync(ct);
                if(bytes.Length is <=0 or >MaxSave)throw new IOException("Checkpoint exceeds limit");
            }
            BinaryPrimitives.WriteInt32BigEndian(header,bytes.Length);
            await stream.WriteAsync(header,ct);
            if(bytes.Length!=0)await stream.WriteAsync(bytes,ct);
        }else{
            await stream.ReadExactlyAsync(header,ct);
            int n=BinaryPrimitives.ReadInt32BigEndian(header);
            if(n is <0 or >MaxSave)throw new InvalidDataException("Invalid checkpoint length");
            if(n==0)return;
            byte[] data=new byte[n];
            await stream.ReadExactlyAsync(data,ct);
            using var zip=new System.IO.Compression.ZipArchive(new MemoryStream(data));
            if(zip.Entries.Count is <2 or >512 || zip.Entries.Sum(e=>e.Length)>256L*1024*1024 ||
               zip.Entries.Any(e=>e.FullName.Contains("..") || e.FullName.Contains(':') ||
                  e.FullName.StartsWith('/') || e.FullName.Contains((char)92)))
                throw new InvalidDataException("Unsafe checkpoint");
            Streaming=true;
            Download=data;
        }
    }
    readonly TaskCompletionSource<Packet> ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string? Error=>failure;
    bool relayed=false;
    public const int MaxPlayers = 8;
    readonly CancellationTokenSource stop = new();
    sealed class Peer
    {
        // The simulation never waits on a slow socket. Retain reliable orders until accepted.
        public readonly Channel<Packet> Outbox=Channel.CreateBounded<Packet>(1);
        public long NextHeartbeat;
        public long Worker;
        public SailorDraft? Draft;
        public readonly List<SailorSpawn> PendingSailors=[];
        public long NextRoll;
        public string? CreationError;
        public string Player="";
        public Route? Motion;
        public int? LastSpeed;
        public long LastReliable;
        public long Probe;
        public int[]? LastInput;
        public bool Refresh;
        public readonly HashSet<string> PreviousLayouts=new();
        public readonly Queue<Order> Orders = new();
        public long SentRevision;
        public int[]? Offered;
        public bool Joined;
        public volatile bool Closed;
    }
    record Exchange(Peer Peer,Packet Packet,TaskCompletionSource<Packet> Reply)
    {
        public readonly long Received=Environment.TickCount64;
        public readonly long Arrival=System.Diagnostics.Stopwatch.GetTimestamp();
    }
    readonly ConcurrentQueue<Exchange> pending = new();
    readonly ConcurrentQueue<string> notices = new();
    readonly List<Peer> members = new();
    readonly SemaphoreSlim handshakes = new(12);
    readonly SemaphoreSlim seats = new(cfg.Dedicated ? MaxPlayers : MaxPlayers-1);
    SslStreamCertificateContext? serverIdentity;
    string? layout;
    int[]? baseline;
    volatile string? failure;
    internal bool LayoutChanged(string current)=>layout!=null && layout!=current;
    public bool Host => cfg.Host;
    public int Players => (cfg.Dedicated ? 0 : 1) + members.Count(p => p.Joined && !p.Closed);
    public void Close() => stop.Cancel();
    public void FlushLog()
    {
        while(notices.TryDequeue(out var note)) log(note);
    }

    public void Submit(Order order) {
        // An authoritative graphical host already applied its local action.
        if(!Persistent)Broadcast(order,null);
    }
    void Broadcast(Order order,Peer? source)
    {
        foreach (var p in members)
            if (p != source && p.Joined && !p.Closed)
            {
                if (p.Orders.Count >= 256) { p.Closed=true; continue; }
                p.Orders.Enqueue(order);
            }
    }
    long publishAt;
    long localHostWorker;
    long[]? lastWorkers;
    readonly HashSet<long> additions=new();
    internal WorldState? RosterUpdate=>Streaming && layout!=null && pending.TryPeek(out var call) &&
        call.Packet.Layout!=layout ? call.Packet.World : null;
    internal bool AdoptRoster(string current){
        if(!Streaming || !pending.TryPeek(out var call) || call.Packet.Layout!=current)return false;
        layout=current;
        foreach(var member in members)member.LastInput=null;
        baseline=call.Packet.Now;
        return true;
    }
    public void Tick(string current, Func<int[]> capture, Action<int,int> write, Func<Order,bool> apply, int? speed=null, Action<int>? followSpeed=null,
        Func<WorldState>? snapshot=null, Action<WorldState,double>? reconcile=null,
        long[]? workers=null,Func<long>? helmsman=null,Func<SailorDraft>? rollSailor=null)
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
        if(layout!=current){
            if(!Persistent)throw new InvalidOperationException("Crew or schedule list changed.");
            bool incremental=workers!=null && lastWorkers!=null && additions.Count>0 &&
                workers.Length==lastWorkers.Length+additions.Count && lastWorkers.Concat(additions).Order().SequenceEqual(workers);
            string prior=layout;
            layout=current;
            baseline=capture();
            foreach(var member in members){
                member.Offered=null;
                if(incremental){member.PreviousLayouts.Add(prior);member.LastReliable=0;}
                else {member.Orders.Clear();member.Refresh=true;}
            }
        }
        lastWorkers=workers;
        additions.Clear();
        bool createdSailor=false;
        members.RemoveAll(p=>p.Closed);
        // A disconnected player's seat stays reserved. A duplicate connection
        // can watch, but only one live peer can issue orders for a worker.
        bool CanCreateFor(Peer p)=>Persistent && rollSailor!=null && workers is {Length:<MaxPlayers} &&
            p.Player!="" && p.Worker==0 && !p.Refresh && !registry.HasOwner(p.Player);
        void Assign(Peer p,long choice=0){
            if(!Persistent || workers==null || p.Refresh || p.Worker!=0)return;
            if(p.Player=="" || members.Any(other=>other.Worker!=0 && other.Player==p.Player))return;
            // A graphical host is also playing. Keep its original crew seat
            // reserved even when a newly hired NPC has a lower object ID.
            if(!cfg.Dedicated && localHostWorker==0)localHostWorker=workers.FirstOrDefault();
            var assigned=registry.Resolve(p.Player,localHostWorker==0?workers:
                workers.Where(id=>id!=localHostWorker).ToArray(),choice);
            if(assigned==0 || members.Any(other=>other.Worker==assigned))return;
            p.Worker=assigned;
            p.Draft=null;
            if(p.Worker!=0)log($"Assigned crew {p.Worker} to seat {members.IndexOf(p)+1}");
        }
        foreach(var member in members)Assign(member);
        bool publishCommand=false;
        for (int n=0;n<MaxPlayers && RosterUpdate==null && pending.TryDequeue(out var call);n++)
        {
            var peer = call.Peer;
            if (peer.Closed) { call.Reply.TrySetCanceled(); continue; }
            var p = call.Packet;
            var local = capture();
            bool priorLayout=Persistent && p.Layout!=layout && peer.PreviousLayouts.Contains(p.Layout);
            if(Persistent && !priorLayout && p.Layout!=layout){
                if(!peer.Joined){
                    peer.Outbox.Writer.TryWrite(new Packet("refresh",[],[],[]));
                    peer.Outbox.Writer.TryComplete();
                }
                peer.Refresh=true;
                call.Reply.TrySetResult(p);
                continue;
            }
            if(Streaming && p.Layout=="refresh"){
                RefreshRequired=true;
                call.Reply.TrySetCanceled();
                return;
            }
            if ((Host && (p.World!=null || p.ServerSpeed!=null)) ||
                (!Host && reconcile!=null && p.World==null) ||
                (!priorLayout && (p.Layout != layout || p.Now.Length != local.Length || p.Before.Length != local.Length)))
            {
                call.Reply.TrySetException(new InvalidDataException("Different crew, schedules or build."));
                continue;
            }
            if (!Host && p.ServerSpeed is int value) followSpeed?.Invoke(value);
            if(!priorLayout)peer.PreviousLayouts.Clear();
            bool firstContact=!peer.Joined;
            if (!peer.Joined)
            {
                peer.Joined=true;
                members.Add(peer);
                log(Host ? $"Players connected: {Players}/{MaxPlayers}" : "Connected to host.");
            }
            Assign(peer);
            if(Streaming){
                Character=p.Character;Choices=p.Choices??[];
                CanCreate=p.CanCreate;Preview=p.Preview;CreationError=p.CreationError;
            }
            // A guest proposes edits against its last offer. The host resolves conflicts
            // using its own copy, ignoring any guest claim about prior values.
            var proposed=Host ? null : p.Now.ToArray();
            for (int i=0;!priorLayout && i<local.Length;i++)
            {
                if (Host)
                {
                    if(Persistent && workers!=null && (peer.Worker==0 || workers.Length==0 ||
                        workers[i*workers.Length/local.Length]!=peer.Worker))continue;
                    if (peer.Offered!=null && local[i]==peer.Offered[i] && p.Now[i]!=local[i] &&
                        (!Persistent || p.Before[i]==local[i]))
                        write(i,p.Now[i]);
                }
                else
                {
                    bool editable=!Streaming || workers==null || (workers.Length>0 &&
                        Character>0 && workers[i*workers.Length/local.Length]==Character);
                    if (editable && !firstContact && local[i]!=baseline![i] && p.Now[i]==baseline[i])
                        proposed![i]=local[i];
                    else if (local[i]!=p.Now[i]) write(i,p.Now[i]);
                }
            }
            foreach (var order in p.Orders){
                if(Host && order.Kind is "move-result" or "sleep-result" or "harvest-result" or "hire-result" or "build-result" or "trade-result" or "demolish-result" or "area-result" or "station-result")continue;
                if(Persistent && workers!=null){
                    if(order.Kind is "roll-sailor" or "create-sailor"){
                        if(!CanCreateFor(peer))continue;
                        peer.LastReliable=0;
                        peer.CreationError=null;
                        if(order.Kind=="roll-sailor"){
                            if(Environment.TickCount64<peer.NextRoll)continue;
                            peer.NextRoll=Environment.TickCount64+300;
                            peer.Draft=rollSailor!();
                            continue;
                        }
                        if(peer.Draft is not {} draft || draft.Preview.Roll!=order.Target){
                            peer.CreationError="Preview changed. Review the latest roll.";
                            continue;
                        }
                        string name=order.Def?.Trim()??"";
                        if(name.Length>32 || name.Any(c=>!char.IsLetterOrDigit(c) && !" .'-".Contains(c))){
                            peer.CreationError="Use up to 32 letters, digits, spaces, periods, hyphens or apostrophes.";
                            continue;
                        }
                        if(draft.Create(name) is not {Id:>0} spawn){
                            peer.CreationError="No crew spawn available. Check the ship or choose a sailor.";
                            continue;
                        }
                        peer.Draft=null;
                        peer.Worker=registry.Resolve(peer.Player,[spawn.Id],spawn.Id);
                        log($"Created and reserved sailor {peer.Worker}");
                        createdSailor=true;
                        additions.Add(spawn.Id);
                        foreach(var m in members)m.PendingSailors.Add(spawn);
                        break;
                    }
                    if(order.Kind=="choose"){
                        Assign(peer,order.Person);
                        peer.LastReliable=0;
                        continue;
                    }
                    long id=peer.Worker;
                    if(id==0 || !workers.Contains(id))continue;
                    if(order.Kind is "move" or "sleep" or "harvest" or "operate-helm" or "station" && order.Person!=id)continue;
                    if(order.Kind is "helm" or "ballast" && helmsman?.Invoke()!=id)continue;
                    if(order.Kind=="transfer" && ((workers.Contains(order.Source) && order.Source!=id) ||
                        (workers.Contains(order.Target) && order.Target!=id)))continue;
                }
                bool ok=apply(order);
                // Flush one authoritative update per simulation tick for interactive orders.
                // Keep periodic helm refreshes on the ordinary movement schedule.
                if(Persistent && order.Kind is "move" or "sleep" or "operate-helm" or "station" or "harvest" or "area")
                    publishCommand=true;
                if(Persistent && order.Kind is "trade" or "build" or "demolish" or "area" or "station"){
                    if(peer.Orders.Count<256)peer.Orders.Enqueue(new(order.Kind+"-result",Mode:ok?1:0));
                }else if(Persistent && order.Kind=="hire"){
                    if(ok)additions.Add(order.Target);
                    if(peer.Orders.Count<256)peer.Orders.Enqueue(new("hire-result",Mode:ok?1:0));
                }else if(Persistent && order.Kind=="harvest"){
                    if(peer.Orders.Count<256)peer.Orders.Enqueue(new("harvest-result",order.Person,Mode:ok?1:0));
                }else if(Persistent && order.Kind=="move"){
                    if(peer.Orders.Count<256)peer.Orders.Enqueue(new("move-result",order.Person,Mode:ok?1:0));
                }else if(Persistent && order.Kind=="sleep"){
                    if(peer.Orders.Count<256)peer.Orders.Enqueue(new("sleep-result",order.Person,Mode:ok?1:0));
                }else if(ok && Host)Broadcast(order,peer);
            }
            if (!Host && p.World!=null) reconcile?.Invoke(p.World,(Environment.TickCount64-call.Received)/1000d);
            var now=capture();
            if (Host && !Persistent) peer.Offered=now;
            baseline=Streaming?p.Now:now;
            if(Persistent || Streaming){
                // Signal local consumption only. Neither network writer waits for a reply.
                call.Reply.TrySetResult(p);
                continue;
            }
            var events = peer.Orders.Take(32).ToArray();
            foreach(var _ in events) peer.Orders.Dequeue();
            var world=Host ? snapshot?.Invoke() : null;
            if(world?.State is {} state){
                if(peer.SentRevision==state.Revision)world=world with {State=null};
                else peer.SentRevision=state.Revision;
            }
            call.Reply.TrySetResult(new(current,Host ? now : p.Now,proposed ?? now,events,
                Host && (cfg.Dedicated || snapshot!=null) ? speed : null,world));
        }
        // The current capture still describes the old crew. Publish the new
        // layout, priorities and actors together on the next simulation tick.
        if(createdSailor)return;
        if((Persistent || Streaming) && members.Count!=0){
            long stamp=Environment.TickCount64;
            if(Persistent && !publishCommand && stamp<publishAt)return;
            if(Persistent)publishAt=stamp+30;
            var values=capture();
            var shared=Persistent?snapshot?.Invoke():null;
            foreach(var member in members){
                if(member.Closed)continue;
                if(Persistent && member.Refresh){
                    if(member.Outbox.Writer.TryWrite(new Packet("refresh",[],[],[])))member.Outbox.Writer.TryComplete();
                    continue;
                }
                if(Streaming && member.Orders.Count==0 && stamp<member.NextHeartbeat &&
                    (member.LastInput??baseline!).AsSpan().SequenceEqual(values))continue;
                var currentWorld=shared;
                if(shared?.State is {} s && s.Revision==member.SentRevision)
                    currentWorld=shared with {State=null};
                if(currentWorld!=null && member.PendingSailors.Count>0)
                    currentWorld=currentWorld with {Sailors=member.PendingSailors.ToArray()};
                if(Persistent && currentWorld is {Sailors:null} && socket!=null &&
                   member.Motion?.Offer(socket,currentWorld,stamp)==true &&
                   currentWorld.State==null && member.Orders.Count==0 && speed==member.LastSpeed &&
                   !publishCommand && stamp-member.LastReliable<100 &&
                   member.Offered!=null && values.AsSpan().SequenceEqual(member.Offered))continue;
                var orders=member.Orders.Take(32).ToArray();
                var frame=new Packet(current, Persistent?values:baseline!, values,orders,
                    Persistent?speed:null,currentWorld,Character:Persistent?member.Worker:0,
                    Choices:Persistent && member.Worker==0 && workers!=null && !registry.HasOwner(member.Player)
                        ? workers.Where(id=>id!=localHostWorker && registry.Free(id)).ToArray():null,
                    CanCreate:CanCreateFor(member),Preview:member.Draft?.Preview,CreationError:member.CreationError);
                if(!member.Outbox.Writer.TryWrite(frame))continue;
                if(currentWorld?.Sailors!=null)member.PendingSailors.Clear();
                member.LastReliable=stamp;
                member.LastSpeed=speed;
                foreach(var _ in orders)member.Orders.Dequeue();
                if(currentWorld?.State is {} sent)member.SentRevision=sent.Revision;
                if(Persistent)member.Offered=values;
                else {member.LastInput=values;member.NextHeartbeat=stamp+500;}
            }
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
            ListenMotion(ct);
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
            socket?.Dispose();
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
    async Task StreamWorld(SslStream stream,Peer peer,Packet initial,CancellationToken ct)
    {
        using var life=CancellationTokenSource.CreateLinkedTokenSource(ct);
        // TLS requires one writer. Probes are independent of the compressed
        // delta history and must never wait for the next simulation update.
        using var writerGate=new SemaphoreSlim(1,1);
        async Task WriteFrame(byte[] frame,CancellationToken token){
            await writerGate.WaitAsync(token).ConfigureAwait(false);
            try{await stream.WriteAsync(frame,token).ConfigureAwait(false);}
            finally{writerGate.Release();}
        }
        // A separate 12-byte control frame keeps ping out of the command
        // encoder and the simulation queue. Keep the last raw RTT, even if high.
        async Task ProbeLoop(){
            var frame=new byte[12];
            BinaryPrimitives.WriteInt32BigEndian(frame,-1);
            using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            do{
                long prior=Volatile.Read(ref peer.Probe);
                if(prior!=0 && System.Diagnostics.Stopwatch.GetElapsedTime(prior).TotalSeconds<3)continue;
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(25));
                await writerGate.WaitAsync(limit.Token);
                try{
                    long stamp=System.Diagnostics.Stopwatch.GetTimestamp();
                    Interlocked.Exchange(ref peer.Probe,stamp);
                    BinaryPrimitives.WriteInt64BigEndian(frame.AsSpan(4),stamp);
                    await stream.WriteAsync(frame,limit.Token);
                }finally{writerGate.Release();}
            }while(await timer.WaitForNextTickAsync(life.Token));
        }
        async Task Receive(){
            long nextEcho=0;
            using var decoder=new WireFrames(!Host);
            var backlog=new Queue<Task<Packet>>();
            byte[] header=new byte[4];
            while(!peer.Closed){
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(35));
                await stream.ReadExactlyAsync(header,limit.Token);
                int n=BinaryPrimitives.ReadInt32BigEndian(header);
                if(Host && n==-1){
                    var probe=new byte[12];
                    header.CopyTo(probe,0);
                    await stream.ReadExactlyAsync(probe.AsMemory(4),limit.Token);
                    long now=Environment.TickCount64;
                    if(now>=nextEcho){
                        nextEcho=now+100;
                        await WriteFrame(probe,limit.Token);
                    }
                    continue;
                }
                if(!Host && n==-1){
                    var echo=new byte[8];
                    await stream.ReadExactlyAsync(echo,limit.Token);
                    long stamp=BinaryPrimitives.ReadInt64BigEndian(echo);
                    if(stamp>0 && Interlocked.CompareExchange(ref peer.Probe,0,stamp)==stamp){
                        var elapsed=System.Diagnostics.Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
                        Volatile.Write(ref ping,(int)Math.Round(elapsed));
                        Volatile.Write(ref lastPingAt,Environment.TickCount64);
                    }
                    continue;
                }
                if(n is <=0 or >1048593)throw new InvalidDataException("Invalid stream length.");
                var bytes=new byte[n];
                await stream.ReadExactlyAsync(bytes,limit.Token);
                var packet=decoder.Decode(bytes);
                if(packet.Now==null || packet.Before==null || packet.Orders==null ||
                   packet.Orders.Length>32 || packet.Orders.Any(o=>o==null))
                    throw new InvalidDataException("Invalid streamed packet.");
                // The host closes the old stream immediately after this marker.
                // Deliver it before EOF can be mistaken for an unexpected loss.
                if(!Host && Streaming && packet.Layout=="refresh"){
                    RefreshRequired=true;
                    return;
                }

                var consumed=new TaskCompletionSource<Packet>(TaskCreationOptions.RunContinuationsAsynchronously);
                pending.Enqueue(new(peer,packet,consumed));
                // Drain bursts without requiring one rendered frame per snapshot.
                // Preserve FIFO, backpressure and all commands and authority deltas.
                backlog.Enqueue(consumed.Task);
                while(backlog.Count>0 && (backlog.Count>=8 || backlog.Peek().IsCompleted))
                    await backlog.Dequeue().WaitAsync(limit.Token);
            }
        }
        // One bounded queue and one encoder per authenticated stream. A slow
        // socket never occupies a thread-pool worker needed by another player.
        void Publish(){
            using var encoder=new WireFrames(Host);
            void Send(Packet message){
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(life.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(25));
                WriteFrame(encoder.Encode(message),limit.Token).GetAwaiter().GetResult();
                if(Host && encoder.Frames%100==0)
                    notices.Enqueue($"World frames {encoder.Frames} raw {encoder.RawBytes} wire {encoder.WireBytes} deltas {encoder.Deltas}");
            }
            if(!Host)Send(initial);
            var queue=peer.Outbox.Reader;
            while(queue.WaitToReadAsync(life.Token).AsTask().GetAwaiter().GetResult())
                while(queue.TryRead(out var packet))Send(packet);
        }
        var reader=Receive();
        var writer=Task.Factory.StartNew(Publish,life.Token,TaskCreationOptions.LongRunning,TaskScheduler.Default);
        Task[] tasks=Host?[reader,writer]:[reader,writer,ProbeLoop()];
        var first=await Task.WhenAny(tasks);
        life.Cancel();
        try { await Task.WhenAll(tasks); } catch { await first; }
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
            bool freeze=Host && Persistent;
            if(freeze)Interlocked.Increment(ref joining);
            try {
            using var loading=CancellationTokenSource.CreateLinkedTokenSource(ct);
            loading.CancelAfter(TimeSpan.FromSeconds(120));
            await Bootstrap(stream,loading.Token);
            var flag=new byte[1];
            while(true)
            {
                using var pulse=CancellationTokenSource.CreateLinkedTokenSource(loading.Token);
                pulse.CancelAfter(TimeSpan.FromSeconds(35));
                bool loaded=ready.Task.IsCompletedSuccessfully;
                byte readyFlag=(Persistent || Streaming)?(byte)32:(byte)1;
                flag[0]=loaded?readyFlag:(byte)0;
                await stream.WriteAsync(flag,pulse.Token);
                await stream.ReadExactlyAsync(flag,pulse.Token);
                if(flag[0]!=0 && flag[0]!=readyFlag)throw new IOException("Watchmates version mismatch. Use 0.32.0 on both ends.");
                if(loaded && flag[0]==readyFlag) break;
                await Task.Delay(200,ct);
            }
            } finally { if(freeze)Interlocked.Decrement(ref joining); }
            var outgoing=await ready.Task.WaitAsync(ct);
            if(Persistent || Streaming){
                peer.Player=await PlayerKeys.Identify(stream,Host,cfg.Profile,ct);
                client.SendBufferSize=16384;
                await WithMotion(stream,peer,outgoing,ct);
                return;
            }
            var encoder=new WireFrames();
            var decoder=new WireFrames();
            while (!ct.IsCancellationRequested && !peer.Closed)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(40));
                var token = timeout.Token;
                if (!Host) await stream.WriteAsync(encoder.Encode(outgoing),token);
                var header = new byte[4];
                await stream.ReadExactlyAsync(header,token);
                int size = BinaryPrimitives.ReadInt32BigEndian(header);
                if (size is <= 0 or > 1048593) throw new InvalidDataException("Invalid packet size.");
                var data = new byte[size];
                await stream.ReadExactlyAsync(data,token);
                var incoming = decoder.Decode(data);
                if (incoming?.Now == null || incoming.Before == null ||
                    incoming.Orders == null || incoming.Orders.Length>32 || incoming.Orders.Any(o=>o==null))
                    throw new InvalidDataException("Invalid session or packet.");
                var reply = new TaskCompletionSource<Packet>(TaskCreationOptions.RunContinuationsAsynchronously);
                pending.Enqueue(new(peer,incoming,reply));
                outgoing = await reply.Task.WaitAsync(token);
                if (Host) await stream.WriteAsync(encoder.Encode(outgoing),token);
            }
        }
        finally { Interlocked.Decrement(ref connected); peer.Closed=true; if(Host) seats.Release(); }
    }
}

// Ordered TLS sessions have one independent send and receive baseline per peer.
// Keep infrequent authority updates separate so motion never invalidates their baseline.
internal sealed class WireFrames(bool continuous=false) : IDisposable
{
    // Only server-to-guest world data shares compression history. The handshake,
    // save, credentials and guest proposals never enter this dictionary.
    BrotliEncoder compressor;
    BrotliDecoder inflater;
    byte[]? scratch;
    public void Dispose(){compressor.Dispose();inflater.Dispose();}
    const int Limit=1048576, Header=17;
    byte[]? baseline;
    long sequence;
    internal long RawBytes, WireBytes, Deltas, Frames;

    public byte[] Encode(Packet packet)
    {
        var w=packet.World;
        bool hasState=w?.State!=null;
        var motion=JsonSerializer.SerializeToUtf8Bytes(hasState?packet with {World=w! with {State=null}}:packet);
        byte[] state=hasState?JsonSerializer.SerializeToUtf8Bytes(w!.State):[];
        if(motion.Length+state.Length>Limit)throw new InvalidDataException("World exceeds packet budget.");
        bool delta=hasState && baseline!=null;
        var previous=baseline;
        // A full state at least once per 60 authority updates, and on every new connection.
        if(hasState && authorityCount++%60==0)delta=false;
        var raw=new byte[motion.Length+state.Length];
        motion.CopyTo(raw,0);
        state.CopyTo(raw,motion.Length);
        if(delta)Difference(raw.AsSpan(motion.Length),previous!);
        var result=continuous ? (scratch??=new byte[4+Header+Limit]) : new byte[4+Header+raw.Length];
        result[4]=delta?(byte)2:hasState?(byte)1:(byte)0;
        BinaryPrimitives.WriteInt64BigEndian(result.AsSpan(5),delta?sequence:0);
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(13),motion.Length);
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(17),state.Length);
        int n=raw.Length;
        if(continuous){
            if(Frames==0 || hasState && !delta){
                if(Frames!=0)compressor.Dispose();
                compressor=new BrotliEncoder(3,19);
            }
            var output=result.AsSpan(4+Header);
            if(compressor.Compress(raw,output,out int used,out int written,false)!=OperationStatus.Done ||
                used!=raw.Length || compressor.Flush(output[written..],out int flushed)!=OperationStatus.Done)
                throw new InvalidDataException("Compressed world exceeds packet budget.");
            n=written+flushed;
            result[4]|=8;
        }else if(System.IO.Compression.BrotliEncoder.TryCompress(raw,result.AsSpan(4+Header),out int compressed,2,20) && compressed<n){
            n=compressed;
            result[4]|=4;
        }else raw.CopyTo(result,4+Header);
        BinaryPrimitives.WriteInt32BigEndian(result,n+Header);
        if(continuous)result=result[..(n+Header+4)];
        else Array.Resize(ref result,n+Header+4);
        if(hasState){baseline=state;sequence=w!.Sequence;}
        Record(raw.Length,result.Length,delta);
        return result;
    }
    int authorityCount;

    // Equal bytes become zero runs. Length changes use a zero-extended or truncated base.
    static void Difference(Span<byte> data,byte[] prior)
    {
        for(int i=0,end=Math.Min(data.Length,prior.Length);i<end;i++)data[i]^=prior[i];
    }
    public Packet Decode(ReadOnlySpan<byte> data)
    {
        if(data.Length<=Header || data.Length>Limit+Header || (continuous ? data[0] is <8 or >10 : data[0]>6))
            throw new InvalidDataException("Invalid frame.");
        var kind=data[0]&3;
        long from=BinaryPrimitives.ReadInt64BigEndian(data[1..]);
        int m=BinaryPrimitives.ReadInt32BigEndian(data[9..]),s=BinaryPrimitives.ReadInt32BigEndian(data[13..]);
        if(m<=0 || m>Limit || s<0 || s>Limit-m || kind==3 || (kind==0)!=(s==0) ||
            (kind==2 ? baseline==null || from!=sequence : from!=0))
            throw new InvalidDataException("Invalid size or delta baseline.");
        byte[] raw=new byte[m+s+(continuous?1:0)];
        if(continuous){
            if(kind==1){inflater.Dispose();inflater=new BrotliDecoder();}
            if(inflater.Decompress(data[Header..],raw,out int used,out int written)!=OperationStatus.NeedMoreData ||
                used!=data.Length-Header || written!=m+s)throw new InvalidDataException("Bad world stream.");
        }else if((data[0]&4)!=0){
            using var decoder=new System.IO.Compression.BrotliDecoder();
            if(decoder.Decompress(data[Header..],raw,out int used,out int written)!=System.Buffers.OperationStatus.Done ||
                written!=raw.Length || used!=data.Length-Header)throw new InvalidDataException("Bad compressed frame.");
        }else{
            if(data.Length-Header!=raw.Length)throw new InvalidDataException("Invalid plain length.");
            data[Header..].CopyTo(raw);
        }
        var p=JsonSerializer.Deserialize<Packet>(raw.AsSpan(0,m))??throw new InvalidDataException();
        if(p.World?.State!=null)throw new InvalidDataException("Unexpected inline state.");
        if(s!=0){
            if(p.World==null || p.World.Sequence<=sequence)throw new InvalidDataException("Old state.");
            var bytes=raw.AsSpan(m,s);
            if(kind==2)Difference(bytes,baseline!);
            var state=JsonSerializer.Deserialize<Authority>(bytes)??throw new InvalidDataException();
            baseline=bytes.ToArray();
            sequence=p.World.Sequence;
            p=p with {World=p.World with {State=state}};
        }
        Record(raw.Length,data.Length+4,kind==2);
        return p;
    }
    void Record(int raw,int wire,bool delta)
    {
        RawBytes+=raw;WireBytes+=wire;Frames++;
        if(delta)Deltas++;
    }
}

// Private keys stay in the local user profile. A fresh challenge binds proof
// of possession to this TLS host, even when another server uses the same player.
internal static class PlayerKeys
{
    internal static string PathFor(int slot)
    {
        if(slot is <1 or >8)throw new ArgumentOutOfRangeException(nameof(slot));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Watchmates","Profiles",$"player-{slot}.pk8");
    }
    static void AtomicWrite(string path,byte[] bytes,bool replace)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            var options=new FileStreamOptions{Access=FileAccess.Write,Mode=FileMode.CreateNew,Share=FileShare.None};
            if(!OperatingSystem.IsWindows())options.UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite;
            using(var file=new FileStream(temp,options)){file.Write(bytes);file.Flush(true);}
            File.Move(temp,path,replace);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    internal static void SaveOwners(string path,Dictionary<string,long> owners)=>
        AtomicWrite(path,JsonSerializer.SerializeToUtf8Bytes(owners),true);

    internal static ECDsa Open(string path)
    {
        if(!File.Exists(path)){
            using var fresh=ECDsa.Create(ECCurve.NamedCurves.nistP256);
            byte[] secret=fresh.ExportPkcs8PrivateKey();
            try{AtomicWrite(path,secret,false);}
            catch(IOException) when(File.Exists(path)){}
            finally{CryptographicOperations.ZeroMemory(secret);}
        }
        var bytes=File.ReadAllBytes(path);
        var key=ECDsa.Create();
        try{
            key.ImportPkcs8PrivateKey(bytes,out int read);
            if(read!=bytes.Length || key.KeySize!=256)throw new InvalidDataException("Invalid player profile.");
            return key;
        }catch{key.Dispose();throw;}
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    internal static async Task<string> Identify(SslStream stream,bool host,string? profile,CancellationToken ct)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token=timeout.Token;
        var message=new byte[72];
        "WM15USER"u8.CopyTo(message);
        (host?stream.LocalCertificate:stream.RemoteCertificate)!.GetCertHash(HashAlgorithmName.SHA256).CopyTo(message,8);
        var nonce=message.AsMemory(40,32);
        // Fixed-size X,Y and IEEE P1363 signature.
        var response=new byte[128];
        if(host){
            RandomNumberGenerator.Fill(nonce.Span);
            await stream.WriteAsync(nonce,token);
            await stream.ReadExactlyAsync(response,token);
            using var verifier=ECDsa.Create(new ECParameters{Curve=ECCurve.NamedCurves.nistP256,
                Q=new ECPoint{X=response[..32],Y=response[32..64]}});
            if(!verifier.VerifyData(message,response.AsSpan(64),HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                throw new AuthenticationException("Player verification failed.");
        }else{
            await stream.ReadExactlyAsync(nonce,token);
            using var signer=Open(profile??PathFor(1));
            var q=signer.ExportParameters(false).Q;
            q.X!.CopyTo(response,0);q.Y!.CopyTo(response,32);
            signer.SignData(message,HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation).CopyTo(response,64);
            await stream.WriteAsync(response,token);
        }
        return Convert.ToHexString(SHA256.HashData(response.AsSpan(0,64)));
    }
}

internal sealed class CrewRegistry
{
    readonly string? path;
    Dictionary<string,long> owners=new();
    public CrewRegistry(string? path)
    {
        this.path=path;
        if(path==null || !File.Exists(path))return;
        owners=JsonSerializer.Deserialize<Dictionary<string,long>>(File.ReadAllBytes(path))
            ??throw new InvalidDataException("Missing crew registry.");
        if(owners.Values.Distinct().Count()!=owners.Count ||
            owners.Any(p=>p.Value<=0 || p.Key.Length!=64 || !p.Key.All(char.IsAsciiHexDigit) || p.Key!=p.Key.ToUpperInvariant()))
            throw new InvalidDataException("Invalid crew registry.");
    }
    public bool HasOwner(string player)=>owners.ContainsKey(player);
    public bool Free(long worker)=>worker>0 && !owners.ContainsValue(worker);
    public long Resolve(string player,long[] workers,long requested)
    {
        if(owners.TryGetValue(player,out var saved))return workers.Contains(saved)?saved:0;
        long free=workers.Contains(requested) && Free(requested)?requested:0;
        if(free==0)return 0;
        var updated=new Dictionary<string,long>(owners){{player,free}};
        if(path!=null)PlayerKeys.SaveOwners(path,updated);
        owners=updated;
        return free;
    }
}
