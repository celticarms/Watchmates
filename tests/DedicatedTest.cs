using System.Net;
using System.Net.Sockets;
using Watchmates;

static class DedicatedTest
{
    public static async Task Run(bool streaming=false)
    {
        int port;
        for(int attempt=0;;attempt++){
            using var socket=new TcpListener(IPAddress.Loopback,0);
            socket.Start();
            port=((IPEndPoint)socket.LocalEndpoint).Port;
            try{
                using var udp=new UdpClient(new IPEndPoint(IPAddress.Loopback,port));
                break;
            }catch(SocketException) when(attempt<9){ }
        }
        var dir=Directory.CreateTempSubdirectory("watchmates-owners-");
        var registry=Path.Combine(dir.FullName,"test.owners.json");
        var profiles=new Dictionary<Link,string>();
        Link StartHost()=>Link.Start(Invite.Create(IPAddress.Loopback,port) with {Dedicated=true,Registry=registry},null,Console.WriteLine,streaming);
        var host=StartHost();
        using var data=new MemoryStream();
        using(var zip=new System.IO.Compression.ZipArchive(data,System.IO.Compression.ZipArchiveMode.Create,true)){
            zip.CreateEntry("world");zip.CreateEntry("crew");
        }
        var clients=new List<Link>();
        int[] world=[4,2];
        int speed=2;
        long serial=0;
        bool locked=true;
        var snapshots=new Dictionary<Link,WorldState>();
        WorldState Capture()=>new(++serial,25,1,2,3,4,0,1,2,3,locked,
            [new(1,4,5,1,2500,Grid:-1,Wet:true,Submerged:true,Air:7.5f,ActiveGear:[12,13]),new(2,5,5,1,2000,Bed:255)],[new(2,"food",3,7,TankUsed:718f),new(19,"Seaweed",20,1,InHand:true)],[new(3,"hull",7,8,0.4f)],new(serial,[2],"trial",[new(4,.15f)],[new(5,[7,8,9])],new([new(9,"panel",1,2,0,1,1)],"journal",[new(2,4,5)],[new(254,[new(6,16,1,0,true,1,false)],2.5f,6)])),[new(1,1,2,0,false,"idle",true),new(2,4,5,1,true,"rest",true,1)],OperatorId:1,InPosition:true,HelmAssigned:true);
        var speeds=new Dictionary<Link,int>();
        var states=new Dictionary<Link,int[]>();
        long[]? crew=null;
        var accepted=new List<Order>();
        int rolls=0,created=0;
        SailorDraft Roll()=>new(new(++rolls,"Test",["Cheerful"],[1,2]),name=>{created++;crew=[41,52,87];return new(87,2,3,name,[]);});
        var updated=new HashSet<Link>();
        void Pump(Link? paused=null){
            while(host.requests.TryDequeue(out var request))request.TrySetResult(data.ToArray());
            host.Tick(created==0?"match":"expanded",()=>world.ToArray(),(i,v)=>world[i]=v,o=>{accepted.Add(o);if(o.Kind=="clamps") locked=false;return false;},speed,snapshot:Capture,workers:crew,helmsman:()=>41,rollSailor:Roll);
            PumpGuests(paused);
        }
        void PumpGuests(Link? paused=null){
            foreach(var c in clients.Where(c=>c!=paused)){
                if(c.RosterUpdate is {} roster){
                    if(roster.Sailors is not [{Id:87,Persona:"Reef"}] || !updated.Add(c) || !c.AdoptRoster("expanded"))
                        throw new Exception("Invalid live crew addition");
                }
                c.Tick(updated.Contains(c)?"expanded":"match",()=>states[c].ToArray(),(i,v)=>states[c][i]=v,_=>true,followSpeed:v=>speeds[c]=v,reconcile:(s,age)=>{
                    if(age<0 || (snapshots.TryGetValue(c,out var last) && last.Sequence>=s.Sequence))
                        throw new Exception("Invalid snapshot ordering");
                    snapshots[c]=s;
                },workers:crew);
            }
        }
        async Task Until(Func<bool> done,string label){
            using var timeout=new CancellationTokenSource(10000);
            while(!done()) { Pump(); await Task.Delay(10,timeout.Token); }
            Console.WriteLine("PASS "+label);
        }
        Link Join(bool udp=true,string? path=null){
            path??=Path.Combine(dir.FullName,Guid.NewGuid()+".pk8");
            var c=Link.Start(Invite.Parse(host.LanCode) with {Profile=path},null,_=>{});
            profiles[c]=path;
            c.MotionEnabled=udp;
            states[c]=[1,1];
            clients.Add(c);
            return c;
        }
        try {
            await Until(()=>host.LanCode!="" && host.Count==0,"empty host");
            for(int i=0;i<8;i++) Join(i!=7);
            await Until(()=>host.Players==8 && clients.All(c=>states[c].SequenceEqual(world)),"eight remote seats receive host priorities");
            await Until(()=>clients.All(c=>speeds.GetValueOrDefault(c,-1)==2),"host speed");
            if(streaming){
                var first=serial;
                await Until(()=>clients.All(c=>snapshots.TryGetValue(c,out var w)&&w.Sequence>first+5),"independent streaming to eight idle guests");
                await Until(()=>clients.All(c=>c.PingMs is >=0),"per-guest server ping on eight idle streams");
                await Until(()=>clients.Take(7).All(c=>c.UdpActive && c.MotionPackets>=4),"seven simultaneous UDP routes");
                if(clients[7].UdpActive || clients[0].TakePose() is not {X:1,Y:2,People.Length:2,OperatorId:1,Throttle:1,InPosition:true,HelmAssigned:true})
                    throw new Exception("Unexpected UDP pose or fallback");
                Console.WriteLine("PASS mixed UDP and reliable-only guests");
                // Drain outstanding inputs, then issue new probes with no host ticks.
                await Task.Delay(60);
                Pump(clients[7]);
                var guest=clients[7];
                var previousPing=guest.PingStamp;
                var frozen=serial;
                for(int i=0;i<100 && guest.PingStamp==previousPing;i++){
                    await Task.Delay(15);
                }
                if(guest.PingStamp<=previousPing || serial!=frozen)
                    throw new Exception("Ping waited for a simulation tick");
                Console.WriteLine("PASS TLS ping with both client and server ticks paused");
                var stalled=clients[0];
                var before=snapshots[stalled].Sequence;
                for(int i=0;i<15;i++){Pump(stalled);await Task.Delay(12);}
                await Task.Delay(20);
                Pump();
                if(snapshots[stalled].Sequence<=before+1)throw new Exception("Burst drained only one frame");
                Console.WriteLine("PASS ordered catch-up after a paused client frame");
                stalled.MotionEnabled=false;
                var prior=snapshots[stalled].Sequence;
                await Until(()=>!stalled.UdpActive && snapshots[stalled].Sequence>prior+45,
                    "reliable snapshots continue through UDP outage");
                stalled.MotionEnabled=true;
                await Until(()=>stalled.UdpActive && stalled.TakePose()?.Sequence>prior+45,
                    "fresh UDP movement resumes without reconnect");
            }
            await Until(()=>clients.All(c=>snapshots.TryGetValue(c,out var w) && w.Locked==true &&
                w.Stock![0].Count==3 && w.Builds![0].Work==0.4f && w.Crew[0].Food==2500 && w.State!.Water[0].Data.SequenceEqual(new byte[]{7,8,9}) && w.State.Damage[0].Damage==.15f && w.State.Loose.Single()==2 &&
                w.State.Sim is {Missions:"journal"} sim && !w.Actors![0].Alive && w.Actors[1] is {Alive:true,State:1} && sim.Poses!.Single().Id==2 && sim.Parts.Single().Id==9 &&
                w.Crew[0] is {Grid:-1,Wet:true,Submerged:true,Air:7.5f} && w.Crew[0].ActiveGear is [12,13] && w.Stock[0].TankUsed==718f && !w.Stock[0].InHand && w.Stock[1] is {Container:1,InHand:true,Count:20} && w.Crew[1].Bed==255 &&
                sim.Benches?.Single() is {Id:254,Current:6,Progress:2.5f,Rows:[{Id:6,Recipe:16,Active:true}]}),
                "world, crew, inventory, blueprint, damage, object, water, death, construction, diving, bed, crafting and mission data received by all clients");
            clients[0].Submit(new("clamps",Mode:0));
            await Until(()=>clients.All(c=>snapshots[c].Locked==false),"server clamp result reaches sender and peers");
            speed=0;
            await Until(()=>clients.All(c=>speeds.GetValueOrDefault(c,-1)==0),"host pause");
            var extra=Join();
            clients.Remove(extra);
            try { await Until(()=>extra.Error=="Session full.","ninth guest refused"); }
            finally { extra.Close(); }
            states[clients[0]][1]=5;
            await Until(()=>world[1]==5 && clients.All(c=>states[c][1]==5),"client change distributed");
            if(streaming){
                crew=[41,52];
                await Until(()=>clients.All(c=>c.Character==0 && c.Choices.SequenceEqual(new long[]{41,52})),"first join offers free workers");
                clients[0].Submit(new("choose",52));
                clients[1].Submit(new("choose",52));
                await Until(()=>clients.Count(c=>c.Character==52)==1 && clients.Count(c=>c.Choices.SequenceEqual(new long[]{41}))==7,"one winner for contested worker");
                clients.First(c=>c.Character==0).Submit(new("choose",41));
                await Until(()=>clients.Count(c=>c.Character!=0)==2,"two crew seats");
                var one=clients.Single(c=>c.Character==41);
                var two=clients.Single(c=>c.Character==52);
                var spectator=clients.First(c=>c.Character==0);
                accepted.Clear();
                var area=new Order("area",X:24,Y:10,Target:36,Source:11,Mode:7,Space:-1);
                one.Submit(new("station",52));
                spectator.Submit(area with { X=1 });
                one.Submit(area);
                two.Submit(new("station",52));
                one.Submit(new("move",52));
                one.Submit(new("sleep",0));
                one.Submit(new("transfer",90,Source:52));
                one.Submit(new("move",41));
                two.Submit(new("helm",Mode:1));
                two.Submit(new("sleep",52));
                spectator.Submit(new("move",41));
                spectator.Submit(new("hire",241,Target:222));
                one.Submit(new("hire-result",Mode:1));
                one.Submit(new("trade-result",Mode:1));
                spectator.Submit(new("demolish",Target:7));
                spectator.Submit(new("trade"));
                two.Submit(new("trade",Trade:new(240,241,6,0,[new("Plank",1)])));
                one.Submit(new("hire",241,Target:231));
                states[one][1]=3;
                await Until(()=>accepted.Count>=6 && states[one][1]==5,"private crew commands, hiring and schedules");
                if(accepted.Count!=6 || !accepted.Contains(area) || !accepted.Contains(new("station",52)) || !accepted.Any(x=>x.Trade?.Lines.Single()==new TradeLine("Plank",1)) || !accepted.Contains(new("hire",241,Target:231)) || !accepted.Contains(new("move",41)) || !accepted.Contains(new("sleep",52)))
                    throw new Exception("Cross-player order accepted");
                one.Close();clients.Remove(one);
                await Until(()=>host.Players==7 && host.Count==7,"owner disconnected");
                if(!host.OfflineOwner(41) || host.OfflineOwner(52))throw new Exception("Offline crew detection");
                var duplicate=Join(path:profiles[two]);
                await Until(()=>snapshots.ContainsKey(duplicate),"second login as same profile");
                if(clients.Any(c=>c.Character==41) || two.Character!=52 || duplicate.Character!=0)
                    throw new Exception("Offline character or active login taken");
                foreach(var c in clients)c.Close();
                clients.Clear();
                await Until(()=>host.Players==0 && host.Count==0,"reserved seats offline");
                host.Close();
                await Task.Delay(200);
                host=StartHost();
                await Until(()=>host.LanCode!="","fresh server");
                var b=Join(path:profiles[two]);
                await Until(()=>b.Character==52,"second owner joins first after restart");
                var a=Join(path:profiles[one]);
                await Until(()=>a.Character==41 && b.Character==52,"both original owners restored");
                if(host.OfflineOwner(41) || host.OfflineOwner(52))throw new Exception("Owner did not reclaim seat");
                var newcomer=Join();
                await Until(()=>newcomer.CanCreate && newcomer.Choices.Length==0,"creation available with no free worker");
                newcomer.Submit(new("roll-sailor"));
                await Until(()=>newcomer.Preview?.Roll==1,"private candidate");
                if(a.Preview!=null || b.Preview!=null || a.CanCreate)throw new Exception("Preview leaked");
                await Task.Delay(350);
                newcomer.Submit(new("roll-sailor"));
                await Until(()=>newcomer.Preview?.Roll==2,"reroll");
                newcomer.Submit(new("create-sailor",Target:1));
                await Until(()=>newcomer.CreationError!=null,"stale roll refused");
                newcomer.Submit(new("create-sailor",Target:2,Def:"Reef"));
                await Until(()=>created==1,"confirmed draft created once");
                await Until(()=>updated.Count==3 && newcomer.Character==87,"all three clients adopt new crew in place");
                if(clients.Any(c=>c.RefreshRequired) || a.Character!=41 || b.Character!=52 || created!=1)
                    throw new Exception("Unexpected refresh or lost ownership");
                crew=null;
                created=0;
            }
            foreach(var c in clients)c.Close();
            clients.Clear();
            await Until(()=>host.Players==0 && host.Count==0,"empty again");
            var back=Join();
            await Until(()=>host.Players==1 && states[back][1]==5,"reconnect retains host priorities");
            if(streaming){
                using var timeout=new CancellationTokenSource(10000);
                while(!back.RefreshRequired){
                    host.Tick("changed",()=>world.ToArray(),(_,_)=>{},_=>false,speed,snapshot:Capture,workers:crew);
                    await Task.Delay(10,timeout.Token);
                }
                Console.WriteLine("PASS roster refresh survives disconnect");
            }
        } finally {host.Close(); foreach(var c in clients)c.Close();dir.Delete(true);}
    }
}
