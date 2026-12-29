using Torpedia.EulerianWaterSim;
using Brutal.Numerics;
using HarmonyLib;
using Torpedia;

namespace Watchmates;

public sealed partial class Mod
{
    static Authority? latest;
    static long applied;
    static HashSet<long> previousLoose=[];
    static long divergence, lastRecovery;
    static List<Thing> Objects()
    {
        var all=new List<Thing>();
        var pool=Things.DensePool;
        foreach(var slot in pool.ActiveSlots)
            if(pool.AtSlot(slot) is {IsDestroying:false,ReferenceId:>0} t)
                all.Add(t);
        return all;
    }
    static string Identity(List<Thing> things)
    {
        using var bytes=new MemoryStream();
        using var writer=new BinaryWriter(bytes);
        foreach(var t in things.OrderBy(t=>t.ReferenceId)){
            writer.Write(t.ReferenceId);
            writer.Write(t.DefId??"");
        }
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.ToArray()));
    }
    static Flood[] CaptureWater()
    {
        // Only the water buffers require the simulation barrier.
        MoleManager.HoldThreads();
        try {
            return GridBaseHandler.AllGridBases.Where(g=>g.MoleManager!=null && g.PeekReferenceId>0)
                .Select(g=>new Flood(g.PeekReferenceId,g.MoleManager.SerializeWater())).ToArray();
        } finally { MoleManager.ReleaseThreads(); }
    }

    static FireCell[] CaptureFires(){
        var fires=new List<FireCell>();
        foreach(var grid in GridBaseHandler.AllGridBases){
            if(grid.PeekReferenceId<=0 || grid.BurningCellCount==0)continue;
            foreach(var burning in grid.BurningCells){
                var c=burning.Cell;
                fires.Add(new(grid.PeekReferenceId,c.X,c.Y,grid.FireAt(c),grid.FuelAt(c)));
            }
        }
        return fires.ToArray();
    }

    // Complete sparse snapshots. A missing cell was extinguished, and a missing
    // progress entry means the job stopped or the resource was exhausted.
    static void ApplyFires(FireCell[] fires){
        foreach(var grid in GridBaseHandler.AllGridBases){
            if(grid.PeekReferenceId<=0)continue;
            if(grid.BurningCellCount==0 && fires.Length==0)continue;
            var remaining=new Dictionary<(int,int),FireCell>();
            foreach(var f in fires)
                if(f.Grid==grid.PeekReferenceId && f.Fire!=0 && !grid.IsOutOfBounds(new Grid2(f.X,f.Y)))
                    remaining[(f.X,f.Y)]=f;
            var clear=new List<LocalGridCoord>();
            foreach(var burning in grid.BurningCells){
                var c=burning.Cell;
                if(!remaining.ContainsKey((c.X,c.Y)))clear.Add(c);
            }
            foreach(var f in remaining.Values){
                LocalGridCoord c=new Grid2(f.X,f.Y);
                if(grid.FireAt(c)!=f.Fire || grid.FuelAt(c)!=f.Fuel)grid.WriteFire(c,f.Fire,f.Fuel);
            }
            foreach(var c in clear)grid.WriteFire(c,0,0);
        }
    }

    static HarvestWork[] CaptureWork(List<Thing> all){
        var work=new List<HarvestWork>();
        foreach(var t in all)
            if(t is IHarvestable h && h.WorkDone>0 && float.IsFinite(h.WorkDone))
                work.Add(new(t.ReferenceId,h.WorkDone));
        return work.ToArray();
    }

    static void ApplyWork(List<Thing> all,HarvestWork[] work){
        var progress=new Dictionary<long,float>();
        foreach(var row in work)
            if(float.IsFinite(row.Done) && row.Done>0)progress[row.Id]=row.Done;
        foreach(var t in all)
            if(t is IHarvestable h && !t.IsDestroying)
                h.WorkDone=Math.Min(progress.GetValueOrDefault(t.ReferenceId),Math.Max(0,h.WorldRequired));
    }

    static Authority CaptureAuthority()
    {
        var all=Objects();
        var simulation=link?.Persistent==true?CaptureSimulation(all):null;
        var damage=all.OfType<Structure>().Where(t=>t.Damage>0)
            .Select(t=>new Impact(t.ReferenceId,t.Damage)).ToArray();
        var deposits=TerrainManager.Features.Where(n=>!n.IsDestroying && n.ReferenceId>0)
            .Select(n=>n.ReferenceId).ToArray();
        return new(serial+1,all.OfType<Item>().Select(i=>i.ReferenceId).ToArray(),
            Identity(all),damage,CaptureWater(),simulation,deposits,CaptureFires(),CaptureWork(all));
    }
    static void ReconcileAuthority(Authority state)
    {
        var all=Objects();
        if(state.Deposits!=null){
            var present=state.Deposits.ToHashSet();
            foreach(var node in TerrainManager.Features.ToArray())
                if(node.ReferenceId>0 && !node.IsDestroying && !present.Contains(node.ReferenceId)){
                    TerrainManager.Features.Remove(node);
                    node.OnDestroy();
                }
            all.RemoveAll(o=>o.IsDestroying || o is ResourceSource && !present.Contains(o.ReferenceId));
        }
        if(state.Fires is {} fires)ApplyFires(fires);
        if(state.Work is {} work)ApplyWork(all,work);
        var impacts=state.Damage.ToDictionary(x=>x.Id,x=>x.Damage);
        foreach(var t in all.OfType<Structure>()){
            float d=impacts.GetValueOrDefault(t.ReferenceId);
            if(d>=0 && d<=t.MaximumHealth && d!=t.Damage)t.Damage=d;
        }
        MoleManager.HoldThreads();
        try { foreach(var f in state.Water){
            var grid=GridBaseHandler.AllGridBases.FirstOrDefault(g=>g.PeekReferenceId==f.Id);
            if(grid?.MoleManager is not {} sim || sim.SerializeWater().AsSpan().SequenceEqual(f.Data))continue;
            sim.RemoveAllWater();
            sim.LoadWater(f.Data);
            grid.UpdateWaterValues();
        }
        } finally { MoleManager.ReleaseThreads(); }
        if(Identity(all)==state.Objects)divergence=0;
        else if(link!.Streaming){
            long now=Environment.TickCount64;
            if(divergence==0){divergence=now;log($"World manifest mismatch ({all.Count} objects).");}
            if(now-divergence>1500)needsRecovery=true;
        }
    }
    static bool needsRecovery;
    static readonly Queue<long> rosterRefreshes=new();
    static void Recover(bool rosterChange=false)
    {
        long now=Environment.TickCount64;
        if(rosterChange){
            while(rosterRefreshes.TryPeek(out var t) && now-t>=12000)rosterRefreshes.Dequeue();
            if(rosterRefreshes.Count>=8)throw new IOException("Repeated roster refresh loop.");
            rosterRefreshes.Enqueue(now);
        }else{
            if(lastRecovery!=0 && now-lastRecovery<12000)throw new IOException("Repeated checkpoint mismatch.");
            lastRecovery=now;
        }
        GameManager.GameSpeed=GameSpeed.Paused;
        vessel=null;
        ResetWorld();
        link=link!.Reconnect();
        reloading=true;
        oldWorld=GameManager.PlayerSubmarine;
        log(rosterChange?"Crew or schedules changed. Refreshing checkpoint.":"Requesting authoritative world replacement.");
    }
    static bool reloading;
    static long serial, received, nextStock;
    static StockState[] stock=[];
    static BuildState[] builds=[];
    static float clockRate=1;
    static readonly Action<Agent,float> setHealth=AccessTools.PropertySetter(typeof(Agent),"CurrentHealth")
        .CreateDelegate<Action<Agent,float>>();
    static readonly AccessTools.FieldRef<Blueprint,float> completed=AccessTools.FieldRefAccess<Blueprint,float>("_completedWork");
    static PortGridBase? Dock => GameManager.CurrentPort?.PortModel?.PortGridBase;

    static void ResetWorld()
    {
        lastMissions=null; actorTasks.Clear(); latest=null; applied=0; previousLoose.Clear(); needsRecovery=false; divergence=0;
        serial=received=nextStock=lastPose=smoothFrames=poseSequence=udpApplied=0; motion=null;
        requestedAt=0;helmAssigned=false;
        posePeriod=34;poseJitter=0;
        stock=[]; builds=[]; deckMotion.Clear();
        clockRate=1;
    }

    // Visibility only. Preserve the native clamp movement, targeting and release logic.
    static readonly AccessTools.FieldRef<PortGridBase,float> railMin=AccessTools.FieldRefAccess<PortGridBase,float>("_scaffoldMinWorldX");
    static readonly AccessTools.FieldRef<PortGridBase,float> railMax=AccessTools.FieldRefAccess<PortGridBase,float>("_scaffoldMaxWorldX");
    static readonly Func<PortClamp,LocalGridCoord,ClampFooting> footing=
        AccessTools.Method(typeof(PortClamp),"CellUnderClamp").CreateDelegate<Func<PortClamp,LocalGridCoord,ClampFooting>>();
    static bool DockVisible(PortGridBase port){
        if(!GameManager.IsDocked || !port.HasDockWinches)return false;
        if(port.PortClampsLocked || port.BothClampsAttached)return true;
        var ship=GameManager.PlayerSubmarine;
        if(ship is null || leftWinch(port)?.PortClamp is not {} clamp)return false;
        float lo=railMin(port),hi=railMax(port);
        if(hi<=lo)return true; // Rail not initialized during loading.
        var head=headPosition(clamp);
        var left=ship.AsLocalPosition(new WorldPosition(lo,head.Y));
        var right=ship.AsLocalPosition(new WorldPosition(hi,head.Y));
        var bounds=ship.LocalBounds;
        int first=Math.Max((int)MathF.Round(left.X),(int)MathF.Round(bounds.Min.X));
        int last=Math.Min((int)MathF.Round(right.X),(int)MathF.Round(bounds.Max.X));
        for(int x=first;x<=last;x++)
            for(int y=(int)MathF.Round(bounds.Max.Y);y>=(int)MathF.Round(bounds.Min.Y);y--){
                var cell=footing(clamp,new Grid2(x,y));
                if(cell==ClampFooting.Hull)return true;
                if(cell==ClampFooting.Blocked)break;
            }
        return false;
    }
    static void FilterDock(ref PortGridBase? __result){
        if(link?.Streaming==true && __result is {} p && !DockVisible(p))__result=null;
    }
    static void HookWorld(Harmony harmony)
    {
        if(!dedicated)
            harmony.Patch(AccessTools.Method(typeof(GameManager).Assembly.GetType("Torpedia.Ui.ThingWindows"),"DockWinches"),
                postfix:new HarmonyMethod(typeof(Mod),nameof(FilterDock)));
        foreach(var method in new[]{"PortWinchIn","PortWinchOut","MoveLeftWinch","MoveRightWinch"})
            harmony.Patch(AccessTools.Method(typeof(PortGridBase),method),
                prefix:new HarmonyMethod(typeof(Mod),nameof(RequestWinch)));
        harmony.Patch(AccessTools.Method(typeof(PortGridBase),"PortWinchToggle"),
            prefix:new HarmonyMethod(typeof(Mod),nameof(RequestClamp)));
        harmony.Patch(AccessTools.Method(typeof(GameTime),"AdvanceFrame"),
            prefix:new HarmonyMethod(typeof(Mod),nameof(DisciplineClock)));
    }
    static bool RequestWinch(PortGridBase __instance,System.Reflection.MethodBase __originalMethod,object[] __args){
        if(!Replica || !ReferenceEquals(__instance,Dock))return true;
        link!.Submit(new("winch",Mode:__args.Length==0?0:Math.Sign((int)__args[0]),Def:__originalMethod.Name));
        return false;
    }
    static void ApplyWinch(Order o){
        if(Dock is not {HasDockWinches:true} p || o.Mode is < -1 or >1)return;
        switch(o.Def){
            case "PortWinchIn":p.PortWinchIn();break;
            case "PortWinchOut":p.PortWinchOut();break;
            case "MoveLeftWinch" when p.CanMoveLeftWinch:p.MoveLeftWinch(o.Mode);break;
            case "MoveRightWinch" when p.CanMoveRightWinch:p.MoveRightWinch(o.Mode);break;
        }
    }
    static readonly AccessTools.FieldRef<PortGridBase,Winch> leftWinch=AccessTools.FieldRefAccess<PortGridBase,Winch>("_leftWinch");
    static readonly AccessTools.FieldRef<PortGridBase,Winch> rightWinch=AccessTools.FieldRefAccess<PortGridBase,Winch>("_rightWinch");
    static DockCable? Cable(bool left){
        if(link?.Persistent!=true || Dock is not {HasDockWinches:true} p)return null;
        var w=left?leftWinch(p):rightWinch(p);
        if(w?.PortClamp is not {} c)return null;
        Grid2 cell=c.AttachCoord;
        var end=c.State==PortClampState.Stowed?headPosition(c):c.ClampPosition;
        if(!float.IsFinite(w.Transform.Position.X+end.X+end.Y))return null;
        // Released cables use non-finite sentinels in native physics.
        static float Size(float x)=>float.IsFinite(x)?Math.Clamp(x,0,256):0;
        return new((int)c.State,w.Transform.Position.X,cell.x,cell.y,end.X,end.Y,
            Size(c.CableLength),Size(c.CableMax),Size(c.CableTarget),c.HasAttachTarget,c.IsAtTarget);
    }
    static readonly Func<PortClamp,Brutal.Numerics.float2> headPosition=
        AccessTools.PropertyGetter(typeof(PortClamp),"HeadPosition").CreateDelegate<Func<PortClamp,Brutal.Numerics.float2>>();
    static void ShowCable(Winch w,DockCable? d){
        if(d==null || w?.PortClamp is not {} c)return;
        if(!Enum.IsDefined((PortClampState)d.State) || !float.IsFinite(d.Head+d.EndX+d.EndY+d.Length+d.Max+d.Target)
            || d.Length is <0 or >4096 || d.X is < -4096 or >4096 || d.Y is < -4096 or >4096)return;
        var end=new Brutal.Numerics.float2(d.EndX,d.EndY);
        if(Math.Abs(w.Transform.Position.X-d.Head)>.001f)w.PlaceHead(d.Head);
        bool changed=(int)c.State!=d.State;
        if(changed || c.HasAttachTarget!=d.HasTarget || c.IsAtTarget!=d.AtTarget ||
           Math.Abs(c.CableLength-d.Length)>.005f || Math.Abs(c.ClampPosition.X-d.EndX)+Math.Abs(c.ClampPosition.Y-d.EndY)>.005f)
            c.Restore((PortClampState)d.State,new Grid2(d.X,d.Y),d.Target,end,d.HasTarget,d.AtTarget,d.Length,d.Max);
        if(changed || d.State==(int)PortClampState.Stowed){
            if(w.Chain.Links.Count!=0)w.Chain.Clear();
            if(d.State==(int)PortClampState.Stowed)return;
            w.Chain.Reseed();
        }
        // The renderer consumes chain segments normally laid out by the fixed step.
        var start=headPosition(c);
        float span=Brutal.Numerics.float2.Distance(start,end);
        if(float.IsFinite(span) && span<256)w.Chain.Layout(w,start,end,Math.Max(span,d.Length));
    }

    static void DisciplineClock(ref float __0)
    {
        if(link is {Host:false} && vessel!=null && clockRate!=1) __0*=clockRate;
    }

    // Send the intended state, not a toggle. Only the server acts on the request.
    static bool RequestClamp(PortGridBase __instance)
    {
        if(link==null || link.Host || vessel==null || !ReferenceEquals(__instance,Dock))return true;
        link.Submit(new("clamps",Mode:__instance.PortClampsLocked?0:1));
        return false;
    }
    static bool ApplyClamps(Order o)
    {
        if(link is {Host:true} && o.Mode is 0 or 1 && Dock is {HasDockWinches:true} port)
            SetClamps(port,o.Mode==1);
        return false; // All peers, including the sender, receive the resulting state.
    }
    static void SetClamps(PortGridBase port,bool locked)
    {
        if(port.PortClampsLocked==locked)return;
        if(locked)port.LowerWinches(); else port.RaiseWinches();
    }

    static bool IsCrewCargo(Item item,Submarine ship)
    {
        if(item.StoredParent is Human {IsWorker:true})return true;
        // A floating item can overlap the ship as it sails past. Respect the
        // native drift state before the geometric deck fallback.
        if(item.StoredParent is null && item.IsAdrift)return false;
        if(item.FindCurrentGridBase() is {} grid)return ReferenceEquals(grid,ship);
        // Loose stacks can rest on the slope inside a hull cell. Torpedia's
        // room/border lookup excludes that cell, even when the item is on deck.
        if(item.StoredParent is not null)return false;
        var cell=ship.AsLocalPosition(item.WorldPosition);
        if(ship.IsOutOfBounds(cell))return false;
        if(ship.FindStructure(cell) is Hull)return true;
        // The centre of a piled item may be above the ship's room border.
        // Only extend the lookup vertically, never sideways over the rail.
        Grid2 g=cell;
        for(int drop=1;drop<=2;drop++){
            Grid2 below=new(g.x,g.y-drop);
            if(ship.IsOutOfBounds(below))break;
            if(ship.FindStructure(below) is Hull)return true;
        }
        return false;
    }

    static Dictionary<long,Item> Cargo(Submarine sub)
    {
        var items=new Dictionary<long,Item>();
        var pool=Items.DensePool;
        foreach(var slot in pool.ActiveSlots)
        {
            var item=pool.AtSlot(slot);
            if(item is not null && !item.IsDestroying && item.Quantity>0 && item.ReferenceId>0 &&
               IsCrewCargo(item,sub))
                items.Add(item.ReferenceId,item);
        }
        return items;
    }

    static BuildState BuildSnapshot(Blueprint b)
    {
        Grid2 cell=b.LocalGridCoord;
        return new(b.ReferenceId,b.BuiltDef.Id,cell.x,cell.y,completed(b),b.Transform.LocalRotation,b.Transform.LocalScale.X,b.Transform.LocalScale.Y);
    }
    static long[] ActiveGear(Human h)
    {
        List<long> ids=[];
        foreach(var slot in h.EntityStorageController.Slots)
            if(slot.Occupant is Equipment {IsEquipped:true} e)ids.Add(e.ReferenceId);
        return ids.ToArray();
    }

    static void ApplyGear(Human h,long[]? active)
    {
        if(active==null)return;
        bool changed=false;
        foreach(var slot in h.EntityStorageController.Slots){
            if(slot.Occupant is not Equipment e)continue;
            bool enabled=Array.IndexOf(active,e.ReferenceId)>=0;
            if(e.IsEquipped==enabled)continue;
            e.IsEquipped=enabled;
            changed=true;
        }
        if(changed)h.RefreshLook();
    }

    static WorldState Snapshot(List<Human> roster)
    {
        var sub=GameManager.PlayerSubmarine!;
        var pos=sub.WorldPosition;
        var rb=sub.Rigidbody;
        var vel=rb.Velocity;

        if(Environment.TickCount64>=nextStock)
        {
            latest=CaptureAuthority();
            stock=Cargo(sub).Values.Select(CaptureItem).ToArray();
            builds=sub.Blueprints.Where(b=>!b.IsDestroying).Select(BuildSnapshot).ToArray();
            nextStock=Environment.TickCount64+200;
        }
        return new(++serial,GameTime.TotalGameTime,pos.X,pos.Y,vel.X,vel.Y,rb.AngularVelocity,
            sub.Throttle,sub.CurrentBallastWaterWeight,sub.CurrentBallastTarget,
            Dock is {HasDockWinches:true} port ? port.PortClampsLocked : null,
            roster.Select(h=>new WorkerState(h.ReferenceId,h.WorldPosition.X,h.WorldPosition.Y,
                h.CurrentHealth,h.Calories.Kcal,h.Rest,h.OnPlayerVessel?0:h.EmbarkedGridBase?.PeekReferenceId??-1,
                h.IsInWater,h.HeadUnderWater,h.OxygenTimeout,h.CurrentBed?.ReferenceId??0,ActiveGear(h))).ToArray(),stock,builds,latest,link?.Persistent==true?CaptureActors():null,
                sub.Helm?.Operator?.ReferenceId??0,sub.Helm?.IsOperatorInPosition==true,sub.Helm?.IsManned==true,
                Cable(true),Cable(false),GameManager.Instance.Currency,CurrentMarket());
    }

    // A short segment from the current displayed position to the next authoritative pose.
    // Discrete state (including deaths and inventory) is never delayed by rendering.
    record Motion(long At,float Duration,float X,float Y,float ToX,float ToY,float Vx,float Vy,
        List<(Agent Agent,float X,float Y,float ToX,float ToY)> People);
    static Motion? motion;
    static long lastPose;
    static float posePeriod=34,poseJitter;
    static long MotionTime()=>System.Diagnostics.Stopwatch.GetTimestamp();
    static long smoothFrames;
    static long poseSequence,udpApplied;
    static void FollowPose(Pose pose)
    {
        if(pose.Sequence<=poseSequence || vessel is not Submarine ship)return;
        var pos=ship.WorldPosition;
        if(Math.Abs(pose.X-pos.X)>64 || Math.Abs(pose.Y-pos.Y)>64 || Math.Abs(pose.Spin)>100)return;
        applying=true;
        try{
            poseSequence=pose.Sequence;
            udpApplied++;
            if(BeginMotion(pose.Vx,pose.Vy,ship,pose.X,pose.Y)==null &&
               (Math.Abs(pose.X-pos.X)>.002f || Math.Abs(pose.Y-pos.Y)>.002f))
                ship.SetGridBasePositionWithContents(new float2(pose.X,pose.Y),false,false);
            var body=ship.Rigidbody;
            body.Velocity=new float2(pose.Vx,pose.Vy);
            body.AngularVelocity=pose.Spin;
            ship.HorizontalSpeed=pose.Vx;
            ship.VerticalSpeed=pose.Vy;
            var live=LiveActors();
            ApplyHelm(ship,pose.Throttle,live.GetValueOrDefault(pose.OperatorId) as Human,
                pose.InPosition,pose.HelmAssigned);
            foreach(var p in pose.People)
                if(live.TryGetValue(p.Id,out var a) && !a.IsDead)MoveAgent(a,p.X,p.Y);
        }finally{applying=false;}
    }
    static Motion? BeginMotion(float vx,float vy,Submarine ship,float x,float y)
    {
        long now=MotionTime(), interval=(long)System.Diagnostics.Stopwatch.GetElapsedTime(lastPose,now).TotalMilliseconds;
        lastPose=now;
        motion=null;
        var p=ship.WorldPosition;
        if(received==0 || interval>1000 || GameManager.GameSpeed==GameSpeed.Paused ||
           Math.Abs(p.X-x)>2 || Math.Abs(p.Y-y)>2)return null;
        // Do not let a burst of delayed packets or a single long stall dominate the filter.
        if(interval>=10){
            float error=Math.Min(interval,125)-posePeriod;
            posePeriod+=.12f*error;
            poseJitter+=.16f*(Math.Abs(error)-poseJitter);
        }
        float window=Math.Clamp(posePeriod+.85f*poseJitter,28,85);
        float speed=GameManager.GameSpeed switch {GameSpeed.Half=>.5f,GameSpeed.Double=>2f,GameSpeed.Quad=>4f,_=>1f};
        return motion=new(now,window,p.X,p.Y,x,y,vx*speed,vy*speed,[]);
    }
    static void MoveAgent(Agent a,float x,float y)
    {
        if(a is Human {CurrentBed:not null})return;
        var p=a.WorldPosition;
        if(motion is {} m && Math.Abs(x-p.X)<2 && Math.Abs(y-p.Y)<2)
            m.People.Add((a,p.X,p.Y,x,y));
        else a.Teleport(new WorldPosition(x,y));
    }
    static void AdvanceMotion()
    {
        if(motion is not {} m || link is not {Streaming:true} || vessel is not Submarine ship)return;
        bool paused=GameManager.GameSpeed==GameSpeed.Paused;
        float elapsed=(float)System.Diagnostics.Stopwatch.GetElapsedTime(m.At).TotalMilliseconds;
        float t=paused?1:Math.Clamp(elapsed/m.Duration,0f,1f);
        if(t<=0)return;
        applying=true;
        try{
            // Carry vessel motion through brief gaps. Never extrapolate actions, health or AI.
            // Blend the prediction in with the target. Adding the full lead
            // to the old position produces a speed surge on each new packet.
            float lead=paused?0:t*Math.Min(elapsed,Math.Min(120,m.Duration+60))*.001f;
            float dx=Math.Clamp(m.Vx*lead,-.25f,.25f),dy=Math.Clamp(m.Vy*lead,-.25f,.25f);
            float x=m.X+(m.ToX-m.X)*t+dx,y=m.Y+(m.ToY-m.Y)*t+dy;
            ship.SetGridBasePositionWithContents(new float2(x,y),false,false);
            FollowDeck(ship);
            foreach(var a in m.People)
                if(!a.Agent.IsDestroying && !a.Agent.IsDead && a.Agent is not Human {CurrentBed:not null} &&
                   (a.X!=a.ToX || a.Y!=a.ToY || a.Agent is Human {IsWorker:true}))
                {
                    bool riding=a.Agent is Human {IsWorker:true,OnPlayerVessel:true};
                    // Show the owner's confirmed walk earlier. Only lead a small, continuous
                    // deck step; never guess a route through walls or predict a task.
                    float blend=t;
                    if(riding && !paused && a.Agent.ReferenceId==link.Character &&
                       actorTasks.GetValueOrDefault(link.Character)=="MoveToTask" &&
                       Math.Abs(a.ToX-a.X)<.5f && Math.Abs(a.ToY-a.Y)<.5f)
                        blend=Math.Min(1f,t*1.65f);
                    a.Agent.Teleport(new WorldPosition(a.X+(a.ToX-a.X)*blend+(riding?dx:0),a.Y+(a.ToY-a.Y)*blend+(riding?dy:0)));
                }
            if(paused || elapsed>=Math.Min(120,m.Duration+60))motion=null;
            if(t<1)smoothFrames++;
        }finally{applying=false;}
    }

    static void Follow(WorldState w,double age,List<Human> roster)
    {
        if(link is not { Host:false } || w.Sequence<=received || w.Crew==null ||
           w.Crew.Length!=roster.Count || w.Stock==null || w.Builds==null ||
           !double.IsFinite(w.Time) || age>1)
            throw new InvalidDataException("Stale or invalid server state.");
        var sub=GameManager.PlayerSubmarine!;
        var pos=sub.WorldPosition;
        var rb=sub.Rigidbody;
        bool positions=!link.Streaming || w.Sequence>poseSequence;
        if((positions && (Math.Abs(w.X-pos.X)>64 || Math.Abs(w.Y-pos.Y)>64)) || Math.Abs(w.Vx)>1000 ||
           Math.Abs(w.Vy)>1000 || Math.Abs(w.Spin)>100)
            throw new InvalidDataException("Vessels too far apart. Reload the same save.");
        if(link.Streaming){
            if(w.Balance is int balance)GameManager.Instance.Currency=balance;
            if(w.Shop is {} shop)SyncMarket(shop);
        }
        if(w.Locked is bool locked)
        {
            if(Dock is not {HasDockWinches:true} port)throw new InvalidDataException("Dock mismatch.");
            if(link.Streaming && w.Left!=null && w.Right!=null){
                ShowCable(leftWinch(port),w.Left);
                ShowCable(rightWinch(port),w.Right);
            }else SetClamps(port,locked);
        }
        // Limit prediction to the time spent waiting for the local game thread.
        var scale=GameManager.GameSpeed switch {
            GameSpeed.Paused=>0f,GameSpeed.Half=>.5f,GameSpeed.Double=>2f,GameSpeed.Quad=>4f,_=>1f};
        float lag=(float)Math.Clamp(age,0,.08)*scale;
        double error=w.Time+lag-GameTime.TotalGameTime;
        if(link.Streaming && Math.Abs(error)>.03){
            GameTime.TotalGameTime=w.Time+lag;
            error=0;
        }
        if(link.Streaming)Clock.Instance?.Update();
        if(Math.Abs(error)>3)throw new InvalidDataException("Game clocks diverged. Reload matching saves.");
        clockRate=scale==0?1:1+Math.Clamp((float)error*1.6f,-.10f,.10f);
        float x=w.X+lag*w.Vx,y=w.Y+lag*w.Vy;
        if(positions){
            poseSequence=w.Sequence;
            if((!link.Streaming || BeginMotion(w.Vx,w.Vy,sub,x,y)==null) && (Math.Abs(x-pos.X)>.002f || Math.Abs(y-pos.Y)>.002f))
                sub.SetGridBasePositionWithContents(new float2(x,y),false,false);
            rb.Velocity=new float2(w.Vx,w.Vy);
            rb.AngularVelocity=w.Spin;
            if(link.Streaming){sub.HorizontalSpeed=w.Vx;sub.VerticalSpeed=w.Vy;}
        }
        if(!link.Streaming)sub.Throttle=w.Throttle;
        sub.CurrentBallastWaterWeight=Math.Clamp(w.Ballast,0,sub.MaxBallastWaterWeight);
        sub.CurrentBallastTarget=w.Target;
        for(int i=0;i<roster.Count;i++)
        {
            var h=roster[i];
            var a=w.Crew[i];
            if(a.Id!=h.ReferenceId || a.Health<=0 || a.Health>h.MaximumHealth+.01f)
                throw new InvalidDataException("Crew identity or health mismatch.");
            if(h.CurrentHealth!=a.Health)setHealth(h,a.Health);
            h.Calories=new Calories(a.Food);
            if(link.Streaming){
                // A checkpoint can put a replica under the covers. Changing
                // AgentState alone leaves the headwear and body hidden.
                bool bedChanged=(h.CurrentBed?.ReferenceId??0)!=a.Bed;
                if(h.CurrentBed is {} bed && bed.ReferenceId!=a.Bed)h.GetOutOfBed(bed);
                if(a.Bed!=0 && h.CurrentBed is null &&
                    Objects().FirstOrDefault(t=>t.ReferenceId==a.Bed) is Bed bunk)
                    resumeBed(h,bunk);
                IGridSpace? grid=a.Grid switch {
                    0=>sub, -1=>World.Instance,
                    _=>GridBaseHandler.AllGridBases.Find(g=>g.PeekReferenceId==a.Grid)
                };
                if(grid!=null && !ReferenceEquals(h.GridSpace,grid)){
                    h.SetEmbarkedGridSpace(grid);
                    h.Teleport(new WorldPosition(a.X,a.Y));
                }
                // Bed occupancy travels reliably, independently of UDP. Discard
                // any segment still walking to the bed, including on wake-up.
                if(bedChanged){
                    motion?.People.RemoveAll(segment=>ReferenceEquals(segment.Agent,h));
                    if(grid!=null && float.IsFinite(a.X) && float.IsFinite(a.Y))
                        h.Teleport(new WorldPosition(a.X+(a.Grid==0?sub.WorldPosition.X-w.X:0),
                            a.Y+(a.Grid==0?sub.WorldPosition.Y-w.Y:0)));
                }
                h.IsInWater=a.Wet;
                if(float.IsFinite(a.Air))h.OxygenTimeout=a.Air;
                if(h.HeadUnderWater!=a.Submerged){
                    if(a.Submerged)CrewCondition.Add(h,CrewConditions.HeadUnderWater,1);
                    else CrewCondition.Remove(h,CrewConditions.HeadUnderWater);
                }
            }
            if(link.Streaming && float.IsFinite(a.Rest))h.Rest=Math.Clamp(a.Rest,0,h.GetMaxRest());
            if(!positions)continue;
            var p=h.WorldPosition;
            float dx=a.X+lag*w.Vx-p.X,dy=a.Y+lag*w.Vy-p.Y;
            float distance2=dx*dx+dy*dy;
            if(distance2>4096)throw new InvalidDataException("Different crew location.");
            if(link.Streaming || distance2>.0025f)MoveAgent(h,p.X+dx,p.Y+dy);
        }
        if(link.Streaming && w.Actors!=null)ApplyActors(w.Actors,positions);
        // A delayed reliable update must not overwrite newer UDP steering state.
        if(link.Streaming && positions)
            ApplyHelm(sub,w.Throttle,roster.Find(h=>h.ReferenceId==w.OperatorId),w.InPosition,w.HelmAssigned);
        if(w.State!=null && w.State.Revision>applied)
        {
            if(link.Streaming){
                if(w.State.Sim is {} sim)ApplySimulation(sim,w,sub);
                ApplyInventory(sub,w.State,w.Stock,w.X,w.Y);
                ReconcileAuthority(w.State);
            }else{
                var local=Cargo(sub);
                foreach(var row in w.Stock)
                    if(local.TryGetValue(row.Id,out var item))ApplyQuantity(item,row);
            }
            foreach(var b in sub.Blueprints)
            {
                if(b.IsDestroying)continue;
                var key=BuildSnapshot(b);
                var host=w.Builds.FirstOrDefault(q=>q.Id==key.Id && q.X==key.X && q.Y==key.Y && q.Def==key.Def);
                if(host!=null && host.Work>=0 && host.Work!=key.Work)
                {
                    completed(b)=host.Work;
                    if(!link.Streaming)b.DoWork(0);
                }
            }
            if(link.Streaming)applied=w.State.Revision;
            nextStock=Environment.TickCount64+300;
        }
        // Refresh after transfers so a newly equipped suit can cover the uniform.
        if(link.Streaming)
            for(int i=0;i<roster.Count;i++)ApplyGear(roster[i],w.Crew[i].ActiveGear);
        received=w.Sequence;
    }
}
