using System.Net;
using Torpedia;
using System.Diagnostics;
using HarmonyLib;


namespace Watchmates;

partial class Link
{
    // Test-only access to the initial snapshot and work priority.
    internal int PriorityForTest => baseline[1];
    internal Packet Initial => ready.Task.IsCompletedSuccessfully ? ready.Task.Result : null;
}

public sealed partial class Mod
{
    // Breathe updates HeadUnderWater itself. Read that result after the call
    // so the very first submerged breath still costs oxygen.
    readonly record struct DeckBreath(OxygenSource? Tank,float Used);
    static long deckBreaths;
    static void BeforeBreath(Human __instance,out DeckBreath __state)
    {
        var tank=__instance.IsWorker && __instance.OnPlayerVessel
            ? __instance.OxygenTank?.OxygenSource : null;
        __state=new(tank,tank?.OxygenTankTimeout??0);
    }
    static void AfterBreath(Human __instance,DeckBreath __state)
    {
        if(__state.Tank is not {} tank || __instance.HeadUnderWater || !__instance.OnPlayerVessel ||
           !ReferenceEquals(tank,__instance.OxygenTank?.OxygenSource) ||
           tank.OxygenTankTimeout<=__state.Used)return;
        tank.OxygenTankTimeout=__state.Used;
        deckBreaths++;
    }

    // Only the game thread touches the simulation. The native exporter owns its
    // snapshot until InFlight clears. The next capture waits for durable publication.
    sealed class Checkpoints(string store,SaveExtras extras)
    {
        readonly string path=Path.GetFullPath("Saves/Network/world.save");
        readonly List<TaskCompletionSource<byte[]>> waiting=[];
        readonly Stopwatch elapsed=new();
        Task<byte[]>? commit;
        Func<bool>? written;
        double captured;
        public bool Busy=>written!=null || commit!=null;

        public void Start(Link? source)
        {
            if(Busy)throw new InvalidOperationException("Checkpoint overlap.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if(source!=null)while(source.requests.TryDequeue(out var waiter))waiting.Add(waiter);
            var save=new CompressedGameSave(new FileInfo(path));
            var previous=GameSave.LastWritten;
            captured=GameTime.TotalGameTime;
            written=()=>GameSave.LastWritten!=previous;
            elapsed.Restart();
            Torpedia.EulerianWaterSim.MoleManager.HoldThreads();
            try{
                save.Save();
                GameSave.CompleteInFlight();
            }finally{Torpedia.EulerianWaterSim.MoleManager.ReleaseThreads();}
            Console.WriteLine($"Capture started at {captured:F3}, initial work {elapsed.ElapsedMilliseconds} ms");
        }
        public void Poll()
        {
            if(!Busy)return;
            if(elapsed.Elapsed.TotalSeconds>30)throw new TimeoutException("Checkpoint timed out.");
            if(written!=null){
                if(GameSave.InFlight)return;
                if(!written())throw new IOException("Checkpoint was not exported.");
                written=null;
                commit=Task.Factory.StartNew(()=>Publish(path,store),CancellationToken.None,
                    TaskCreationOptions.LongRunning,TaskScheduler.Default);
            }
            if(commit is not {IsCompleted:true})return;
            var bytes=commit.GetAwaiter().GetResult();
            commit=null;
            foreach(var waiter in waiting)waiter.TrySetResult(bytes);
            waiting.Clear();
            Console.WriteLine($"Checkpoint {bytes.Length} bytes at {captured:F3}, committed in {elapsed.ElapsedMilliseconds} ms");
        }
        public void Drain(Action step)
        {
            while(Busy){
                if(written!=null)step();
                Poll();
                if(Busy)Thread.Sleep(3);
            }
        }
        byte[] Publish(string path,string store)
        {
            extras.Append(path);
            if(new FileInfo(path).Length is <=0 or >33554432)throw new InvalidDataException("Checkpoint exceeds limit.");
            var bytes=File.ReadAllBytes(path);
            using(var archive=new System.IO.Compression.ZipArchive(new MemoryStream(bytes))) {
                if(archive.Entries.Count is <2 or >512 || archive.Entries.Sum(e=>e.Length)>268435456)
                    throw new InvalidDataException("Invalid save.");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(store)!);
            var temp=store+"."+Guid.NewGuid().ToString("N");
            try{
                using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write)){
                    output.Write(bytes);
                    output.Flush(true);
                }
                if(File.Exists(store))File.Replace(temp,store,store+".previous");
                else File.Move(temp,store);
            }finally{if(File.Exists(temp))File.Delete(temp);}
            return bytes;
        }
    }

    internal static int RunWorld(string[] args, Action step)
    {
        new Harmony("watchmates.headless.breath").Patch(AccessTools.Method(typeof(Human),"Breathe"),
            prefix:new HarmonyMethod(typeof(Mod),nameof(BeforeBreath)),
            postfix:new HarmonyMethod(typeof(Mod),nameof(AfterBreath)));
        var clock = Stopwatch.StartNew();
        while (GameManager.GameState is not (GameState.Paused or GameState.Running) ||
              GameManager.PlayerSubmarine == null)
        {
            if (clock.Elapsed.TotalSeconds > 60 || GameManager.GameState == GameState.GameOver)
                throw new Exception("World entry failed: " + GameManager.GameState);
            step();
            Thread.Sleep(5);
        }
        Console.WriteLine("Submarine loaded. State " + GameManager.GameState);
        var pool = Agents.DensePool;
        int workers = 0, asleep = 0;
        foreach (var slot in pool.ActiveSlots)
            if (pool.AtSlot(slot) is Human h && !h.IsDead && h.IsWorker) {
                workers++;
                if(h.State==AgentState.Sleep)asleep++;
            }
        bool create=args.Length>3 && args[3]=="--create-crew";
        int count=2;
        if(create && (args.Length!=5 || File.Exists(args[4])))throw new ArgumentException("Provide a new output path.");
        if(create || (args.Length>3 && args[3]=="--serve" && !File.Exists(Environment.GetEnvironmentVariable("WM_STATE"))
            && int.TryParse(Environment.GetEnvironmentVariable("WM_START_CREW"),out count) && count is >=1 and <=8)){
            while(workers<count){
                var human=ThingCreator.CreateStartingCrewMember(GameManager.PlayerSubmarine,Persona.CreateNewPersona());
                if(human is not {IsWorker:true,IsDead:false})throw new InvalidOperationException("Unable to create starting crew");
                workers++;
            }
        }
        Console.WriteLine($"Living crew workers: {workers}");
        if(create){
            if(workers!=2)throw new InvalidOperationException("Expected two crew.");
            GameManager.GameSpeed=GameSpeed.Paused;
            var seed=new Checkpoints(args[4],new SaveExtras("Saves/Test/world.save"));
            seed.Start(null);
            seed.Drain(step);
            return 0;
        }
        if(asleep>0)Console.WriteLine($"Sleeping crew workers: {asleep}");
        if(args.Length==4 && args[3]=="--inventory-test")return InventoryTest();
        if(args.Length>3 && args[3]=="--self-test")TestFlood();
        if (args.Length == 4 && args[3] == "--join-test") return JoinTest(step);
        bool test = args.Length > 3 && args[3] == "--self-test";
        bool serve = args.Length > 3 && args[3] == "--serve";
        bool network = test || serve;
        int frames = network ? 0 : args.Length > 4 ? int.Parse(args[4]) : 600;
        if (!network && frames < 1) throw new ArgumentException("Expected a positive frame count.");
        string statePath=Environment.GetEnvironmentVariable("WM_STATE")??args[2]+".watchmates";
        long due=Environment.TickCount64+60000;
        bool dirty=false;
        var checkpoints=new Checkpoints(statePath,new SaveExtras("Saves/Test/world.save"));
        if (network)
        {
            if (workers == 0) throw new InvalidOperationException("No living crew workers in this save.");
            IPAddress address = serve && args.Length > 4 ? IPAddress.Parse(args[4]) : IPAddress.Loopback;
            serverPort = serve && args.Length > 5 ? int.Parse(args[5]) : 47381;
            if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
               address.Equals(IPAddress.Any) || serverPort is < 1024 or > 65535)
                throw new ArgumentException("Use one local IPv4 address and a port from 1024 to 65535.");
            if (test)
            {
                using var socket = new System.Net.Sockets.TcpListener(address, 0);
                socket.Start();
                serverPort = ((IPEndPoint)socket.LocalEndpoint).Port;
            }
            log = Console.WriteLine;
            dedicated = true;
            HookOrders();
            link = Link.Start(Invite.Create(address, serverPort) with { Dedicated = true,
                Registry=serve?statePath+".owners.json":null }, null, log,serve);
            GameManager.GameSpeed = GameSpeed.Paused;
            resumeSpeed = GameSpeed.Normal;
        }
        else GameManager.GameSpeed = GameSpeed.Normal;
        var quit = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; quit.Cancel(); };
        var initialTime = GameTime.TotalGameTime;
        Guard.physics = Guard.crew = 0;
        Link client = null;
        int[] state = null;
        bool joined = false, disconnected = false;
        int ticks = 0, requested = -1;
        double deadline = 0;
        clock.Restart();
        try
        {
            while (!quit.IsCancellationRequested)
            {
                if (network)
                {
                    checkpoints.Poll();
                    if(serve && GameManager.GameState is (GameState.Running or GameState.Paused)){
                        dirty |= link.Players>0;
                        // A loading guest does not stop a player already in the world.
                        // A world event can pause the game without an interactive
                        // host to dismiss it. Resume only an occupied live world.
                        if(link.Players>0 && resumeSpeed==null && !checkpoints.Busy &&
                                GameManager.GameState==GameState.Paused && GameManager.GameSpeed==GameSpeed.Paused &&
                                GameManager.PlayerSubmarine is not null && !quit.IsCancellationRequested){
                            Console.WriteLine($"Resuming occupied headless world at {GameTime.TotalGameTime:F3}");
                            GameManager.GameSpeed=GameSpeed.Normal;
                        }
                        if(!checkpoints.Busy && (!link.requests.IsEmpty ||
                            (dirty && (Environment.TickCount64>=due || link.Players==0)))){
                            checkpoints.Start(link);
                            due=Environment.TickCount64+60000;
                            dirty=false;
                        }
                    }
                    Frame();
                    if(serve && link?.Players>0 && ticks%6==0 && File.Exists("/run/watchmates/measure")){
                        var ship=GameManager.PlayerSubmarine;
                        var worker=Objects().OfType<Human>().FirstOrDefault(a=>a.IsWorker && !a.IsDead);
                        if(worker!=null && ship!=null){
                            var p=ship.WorldPosition;
                            var a=worker.WorldPosition;
                            Console.WriteLine(FormattableString.Invariant($"MEASURE {DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()},{GameTime.TotalGameTime:F4},{serial},{p.X:F4},{p.Y:F4},{a.X:F3},{a.Y:F3},{Identity(Objects()).Substring(0,12)},{ship.HullPieces.Count},{string.Join(";",Cargo(ship).Keys.Order())}"));
                        }
                    }
                    while (messages.Reader.TryRead(out var line))
                        if (!test || !line.StartsWith("Private invite")) Console.WriteLine(line);
                    if (link == null) throw new IOException("Host stopped");
                    if (test)
                    {
                        if (clock.Elapsed.TotalSeconds > 25) throw new TimeoutException("Local client test");
                        if (!disconnected && link.LanCode != "" && link.Initial is Packet packet)
                        {
                            client ??= Link.Start(Invite.Parse(link.LanCode), null, Console.WriteLine);
                            state ??= packet.Now.ToArray();
                            client.Tick(packet.Layout, () => state.ToArray(), (i, v) => state[i] = v, _ => true);
                            if (client.Players == 2 && link.Players == 1 && GameManager.GameState == GameState.Running) joined = true;
                            if (joined && requested < 0)
                            {
                                requested = state[1] == 3 ? 2 : 3;
                                state[1] = requested;
                            }
                            if (joined && Guard.physics >= 120 && Guard.crew > 0 && link.PriorityForTest == requested)
                            {
                                Console.WriteLine("PASS remote work priority confirmed by world capture");
                                client.Close();
                                disconnected = true;
                            }
                        }
                        if (disconnected && link.Players == 0 && GameManager.GameSpeed == GameSpeed.Paused)
                        {
                            Console.WriteLine("PASS loopback join, simulation, disconnect and pause");
                            break;
                        }
                    }
                }
                step();
                // The graphical renderer normally releases this barrier after it consumes the water frame.
                foreach(var grid in GridBaseHandler.AllGridBases)
                    if(grid.MoleManager is {CurrentMode:Torpedia.EulerianWaterSim.MoleManager.Mode.ReadyToRender} sim)
                        sim.CurrentMode=Torpedia.EulerianWaterSim.MoleManager.Mode.ReadyToCalculate;
                ticks++;
                if (ticks % 600 == 0) Console.WriteLine($"Frames {ticks}, state {GameManager.GameState}, game time {GameTime.TotalGameTime:F3}, deck draws prevented {deckBreaths}");
                if (!network && ticks >= frames) break;
                if (network)
                {
                    deadline = Math.Max(deadline + 1000d / 60, clock.Elapsed.TotalMilliseconds - 100);
                    int delay = (int)(deadline - clock.Elapsed.TotalMilliseconds);
                    if (delay > 0) Thread.Sleep(delay);
                }
            }
            Console.WriteLine($"Game time {initialTime:F4} -> {GameTime.TotalGameTime:F4}, physics steps {Guard.physics}, human ticks {Guard.crew}");
            if (!serve && (quit.IsCancellationRequested || Guard.physics == 0 || Guard.crew == 0 || GameTime.TotalGameTime <= initialTime))
                throw new Exception("Simulation did not complete the requested test.");
            return 0;
        }
        finally {
            client?.Close(); link?.Close();
            if(serve && quit.IsCancellationRequested){
                GameManager.GameSpeed=GameSpeed.Paused;
                checkpoints.Drain(step);
                if(dirty){checkpoints.Start(null);checkpoints.Drain(step);}
            }
        }
    }
}
