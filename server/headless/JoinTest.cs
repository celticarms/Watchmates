using System.Diagnostics;
using Torpedia;

namespace Watchmates;

public sealed partial class Mod
{
    internal static void ReceiveWorld(string file)
    {
        var guest=Invite.Parse(Console.ReadLine()??throw new IOException("Expected invite on stdin."));
        log=Console.WriteLine;
        link=Link.Start(guest,null,log);
        var wait=Stopwatch.StartNew();
        while(link.Download==null){
            if(link.Error!=null || wait.Elapsed.TotalSeconds>45)throw new IOException(link.Error??"No checkpoint.");
            Thread.Sleep(20);
        }
        File.WriteAllBytes(file,link.Download);
        Console.WriteLine($"{Environment.MachineName} received {link.Download.Length} bytes");
        link.Download=null;
    }

    // Runs in the isolated headless world. Never write the mutated test world to disk.
    static void CheckDeckBreath(Human worker)
    {
        if(!worker.OnPlayerVessel || worker.HeadUnderWater ||
            worker.OxygenTank?.OxygenSource is not {} tank)return;
        var saved=tank.OxygenTankTimeout;
        try{
            tank.OxygenTankTimeout=2;
            BeforeBreath(worker,out var deck);
            tank.OxygenTankTimeout=3;
            AfterBreath(worker,deck);
            if(tank.OxygenTankTimeout!=2)throw new Exception("Deck oxygen loss");
            BeforeBreath(worker,out var dive);
            CrewCondition.Add(worker,CrewConditions.HeadUnderWater,1);
            tank.OxygenTankTimeout=3;
            AfterBreath(worker,dive);
            if(tank.OxygenTankTimeout!=3)throw new Exception("Submerged oxygen draw cancelled");
            CrewCondition.Remove(worker,CrewConditions.HeadUnderWater);
            BeforeBreath(worker,out var refill);
            tank.OxygenTankTimeout=0;
            AfterBreath(worker,refill);
            if(tank.OxygenTankTimeout!=0)throw new Exception("Refill cancelled");
            Console.WriteLine($"PASS deck, submersion and refill for {worker.ReferenceId}");
        }finally{
            if(worker.HeadUnderWater)CrewCondition.Remove(worker,CrewConditions.HeadUnderWater);
            tank.OxygenTankTimeout=saved;
        }
    }

    static int InventoryTest()
    {
        var ship=GameManager.PlayerSubmarine!;
        var people=Objects().OfType<Human>().Where(h=>h.IsWorker && h.IsAlive && h.CarriedItem is null).Take(2).ToArray();
        var stock=Cargo(ship).Values.Select(CaptureItem).ToArray();
        var deck=stock.FirstOrDefault(r=>r.Def=="Seaweed" && r.Count>=2 && r.Container==0);
        if(people.Length!=2 || deck is null)
            throw new InvalidOperationException("Use a save with two free hands and a stack of seaweed on deck.");
        foreach(var worker in people)CheckDeckBreath(worker);
        var state=CaptureAuthority();
        var id=Objects().Max(t=>t.ReferenceId)+1;
        var split=deck with {Id=id,Count=1};
        var reduced=stock.Select(r=>r.Id==deck.Id?r with {Count=r.Count-1}:r).ToArray();
        var splitState=state with {Loose=[..state.Loose,id]};
        void Check(Authority frame,StockState[] rows)
        {
            ApplyInventory(ship,frame,rows,ship.WorldPosition.X,ship.WorldPosition.Y);
            var actual=Cargo(ship);
            if(actual.Count!=rows.Length)throw new Exception($"Expected {rows.Length} items, found {actual.Count}");
            foreach(var expected in rows){
                var got=CaptureItem(actual[expected.Id]);
                if(got.Def!=expected.Def || got.Count!=expected.Count || got.Container!=expected.Container ||
                   got.InHand!=expected.InHand || got.TankUsed!=expected.TankUsed)
                    throw new Exception($"Inventory mismatch, expected {expected}, got {got}");
            }
        }
        Check(state,stock);
        foreach(var worker in people){
            StockState[] held=[..reduced,split with {Container=worker.ReferenceId,InHand=true}];
            Check(splitState,held);
            Check(splitState,held);
        }
        Check(splitState,[..reduced,split]);
        var replica=Cargo(ship)[id];
        var position=replica.Transform.Position;
        replica.SetAndCacheWorldPosition(new Brutal.Numerics.float2(position.X+80,position.Y));
        Check(state,stock);
        if(Objects().Any(t=>t.ReferenceId==id))
            throw new Exception("Deleted stack survived outside the local cargo grid.");
        var snapshot=CaptureSimulation(Objects());
        var loose=Cargo(ship)[deck.Id];
        var start=loose.Transform.Position;
        loose.SetAndCacheWorldPosition(new Brutal.Numerics.float2(start.X+2,start.Y));
        ApplyItemPoses(ship,Objects().ToDictionary(t=>t.ReferenceId),stock,snapshot);
        if(loose.Transform.Position.X!=start.X || loose.Transform.Position.Y!=start.Y)
            throw new Exception("Loose stack position did not reconcile.");
        var shifted=snapshot with {CargoOriginX=ship.WorldPosition.X-1.25f};
        ApplyItemPoses(ship,Objects().ToDictionary(t=>t.ReferenceId),stock,shifted);
        FollowDeck(ship);
        FollowDeck(ship);
        if(Math.Abs(loose.Transform.Position.X-start.X-1.25f)>.001f)
            throw new Exception("Deferred cargo frame did not preserve deck offset.");
        ApplyItemPoses(ship,Objects().ToDictionary(t=>t.ReferenceId),stock,snapshot);
        Console.WriteLine("PASS deck offset and repeated physics placement");
        // A passing hull overlaps a floating stack. Only the replica's
        // coordinate frame should change, never the server's physics.
        var setDrift=HarmonyLib.AccessTools.PropertySetter(typeof(Item),nameof(Item.IsAdrift))
            .CreateDelegate<Action<Item,bool>>();
        bool originalDrift=loose.IsAdrift;
        try{
            setDrift(loose,true);
            var passing=Cargo(ship).Values.Select(CaptureItem).ToArray();
            if(passing.Any(row=>row.Id==deck.Id))throw new Exception("Adrift stack classified as deck cargo");
            ApplyItemPoses(ship,Objects().ToDictionary(t=>t.ReferenceId),passing,shifted);
            FollowDeck(ship);
            if(Math.Abs(loose.Transform.Position.X-start.X)>.001f)
                throw new Exception("Adrift stack followed passing ship");
        }finally{setDrift(loose,originalDrift);}
        Console.WriteLine("PASS adrift stack keeps world coordinates");
        Check(state,stock);
        Console.WriteLine("PASS inventory split, pickup, repeat, handoff, stow and removal");
        return 0;
    }

    static int JoinTest(Action step)
    {
        HookOrders();
        var start=GameTime.TotalGameTime;
        Console.WriteLine($"Loaded time {start:F3}");
        var watch=Stopwatch.StartNew();
        try {
            while(watch.Elapsed.TotalSeconds<45){
                Frame();
                if(link==null || reloading)throw new IOException("World rejected.");
                if(received>0 && watch.Elapsed.TotalSeconds>7 && GameTime.TotalGameTime>start+1 && divergence==0){
                    Console.WriteLine($"PASS late join from {start:F3} to {GameTime.TotalGameTime:F3}, {Objects().Count} objects, sequence {received}");
                    return 0;
                }
                step();
                Thread.Sleep(16);
            }
            throw new TimeoutException("Late join did not advance.");
        }finally{link?.Close();}
    }
}
