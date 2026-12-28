using HarmonyLib;
using Torpedia;
using Brutal.Numerics;
using System.Reflection;

namespace Watchmates;

public sealed partial class Mod
{
    static readonly MethodInfo move = AccessTools.Method(typeof(Human),"OrderMove",
        [typeof(GridBase),typeof(Grid2),typeof(bool)]);
    [ThreadStatic] static bool replay;
    // Both Build overloads can return the same blueprint. Remember the object
    // without keeping it alive after the game has discarded it.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Blueprint,object> submittedBuilds=new();
    static void HookOrders()
    {
        var harmony = new Harmony("watchmates.orders");
        void Hook(MethodInfo method,string name) =>
            harmony.Patch(method,postfix:new HarmonyMethod(typeof(Mod),name));
        harmony.Patch(AccessTools.Method(typeof(HarvestTask),"Create",[typeof(IHarvestable),typeof(Human)]),
            prefix:new HarmonyMethod(typeof(Mod),nameof(RouteHarvest)));
        HookHelm(harmony);
        HookWorld(harmony);
        HookAuthority(harmony);
        harmony.Patch(AccessTools.Method(typeof(Human),"MoveToMousePosition",
            [typeof(LocalGridCoord),typeof(IGridSpace)]),
            prefix:new HarmonyMethod(typeof(Mod),nameof(DeckClick)));
        harmony.Patch(AccessTools.Method(typeof(InteractionPanel),"DispatchRow"),
            prefix:new HarmonyMethod(typeof(Mod),nameof(RestRow)));
        harmony.Patch(AccessTools.Method(typeof(ShipEditor),"OnPressedButtonCrewToBed"),
            prefix:new HarmonyMethod(typeof(Mod),nameof(RestCrew)));
        harmony.Patch(move,prefix:new HarmonyMethod(typeof(Mod),nameof(RouteMove)),
            postfix:new HarmonyMethod(typeof(Mod),nameof(Moved)));
        Hook(AccessTools.Method(typeof(Submarine),"ReceiveBridgeOrder",[typeof(BridgeOrder)]),nameof(Bridge));
        foreach(var method in typeof(ThingCreator).GetMethods().Where(m=>m.Name=="Build" && m.ReturnType==typeof(Blueprint)))
            Hook(method,method.GetParameters().Length==5 ? nameof(Placed) : nameof(Transformed));
    }
    static bool RestRow(InteractionObject __0){
        if(!Replica || __0.Interaction!=Interaction.GoToBed)return true;
        var target=__0.InteractionTarget;
        var human=target as Human ?? CursorManager.Instance.SelectedHuman;
        if(human is not {IsWorker:true}){MoveNotice("Select a crew member first");return false;}
        if(!Mine(human))return false;
        link!.Submit(new("sleep",human.ReferenceId,Target:(target as Bed)?.ReferenceId??0));
        MoveNotice("Sleep order sent");
        return false;
    }
    static bool RestCrew(){
        if(!Replica)return true;
        if(MyWorker is not {} me)return false;
        link!.Submit(new("sleep",me.ReferenceId));
        MoveNotice("Sleep order sent");
        return false;
    }
    static readonly Func<Human,bool> canSleepHere=AccessTools.PropertyGetter(typeof(Human),"CanSleepOnFloor").CreateDelegate<Func<Human,bool>>();
    static bool RestOrder(Order order,List<Human> crew){
        bool accepted=false;
        foreach(var worker in crew){
            if(order.Person!=0 && worker.ReferenceId!=order.Person)continue;
            if(worker.State==AgentState.Sleep || worker.Task is Torpedia.Tasks.SleepInBedTask){accepted=true;continue;}
            if(!worker.IsAlive || !worker.OnPlayerVessel || (order.Person==0 && !worker.FreeForWork))continue;
            var bed=order.Target==0?worker.BunkToSleepIn():Objects().OfType<Bed>().FirstOrDefault(b=>
                b.ReferenceId==order.Target && !b.IsMedicalBed && ReferenceEquals(b.Parent,GameManager.PlayerSubmarine) &&
                b.Task is null && (!b.IsAssigned || ReferenceEquals(b.AssignedOwner,worker)));
            if(bed is not null){
                worker.Task?.Cancel();
                Torpedia.Tasks.SleepInBedTask.Create(bed,worker);
                accepted|=worker.Task is Torpedia.Tasks.SleepInBedTask;
            }else if(order.Target==0 && canSleepHere(worker)){
                worker.Task?.Cancel();
                worker.State=AgentState.Sleep;
                accepted=true;
            }
        }
        log($"Sleep order for {order.Person} accepted {accepted}");
        return accepted;
    }
    static bool Local(GridBase grid) => !replay && link != null && vessel != null &&
        ReferenceEquals(grid,vessel) && ReferenceEquals(grid,GameManager.PlayerSubmarine);
    static long moveUntil;
    // Resolve clicks on our own deck before the native mouse path can convert
    // a moving vessel's local coordinates to a world-space swim order.
    static bool DeckClick(Human __instance,LocalGridCoord __0,IGridSpace __1)
    {
        if(!Replica || !__instance.OnPlayerVessel || __1 is not Submarine sub ||
           !ReferenceEquals(sub,vessel))return true;
        if(!Mine(__instance))return false;
        Grid2 cell=__0;
        if(sub.IsOutOfBounds(cell))return true;
        if(!sub.IsValidWalkable(cell)){
            var above=new Grid2(cell.x,cell.y+1);
            if(sub.IsOutOfBounds(above) || !sub.IsValidWalkable(above))return true;
            cell=above;
        }
        return RouteMove(__instance,sub,cell,false);
    }
    static string moveNotice="";
    static void MoveNotice(string text){
        moveNotice=text;
        moveUntil=Environment.TickCount64+5000;
        log(text);
    }
    static bool RouteMove(Human __instance,GridBase __0,Grid2 __1,bool __2)
    {
        if(!Replica)return true;
        if(!__instance.IsWorker || __instance.IsDead)return false;
        if(!Mine(__instance))return false;
        long target=ReferenceEquals(__0,vessel)?0:__0 is null?-1:__0.PeekReferenceId;
        if(target==0 && !ReferenceEquals(__0,vessel)){
            MoveNotice("Move unavailable on this grid");
            return false;
        }
        link!.Submit(new("move",__instance.ReferenceId,__1.x,__1.y,__2?1:0,Target:target));
        MoveNotice($"Move sent ({__1.x}, {__1.y})");
        return false;
    }
    static void Moved(Human __instance,GridBase __0,Grid2 __1,bool __2)
    {
        if (link?.Streaming!=true && Local(__0) && __instance.IsWorker)
            link!.Submit(new("move",__instance.ReferenceId,__1.x,__1.y,__2?1:0));
    }
    static void Bridge(Submarine __instance,BridgeOrder __0)
    {
        if (Local(__instance)) link!.Submit(new("bridge",Mode:(int)__0));
    }
    static void Transformed(GridBase __0,LocalGridCoord __1,StructureDef __2,Torpedia.Compat.Transform __3,Blueprint? __result)
    {
        if(Local(__0) && __result is not null)
            Placed(__0,__1,__2,__3.LocalRotation,__3.LocalScale,__result);
    }
    static void Placed(GridBase __0,LocalGridCoord __1,StructureDef __2,float __3,float2 __4,Blueprint? __result)
    {
        // Streaming guests submit in BuildIntent. Replicating a server blueprint is not a new order.
        if (link?.Streaming==true || !Local(__0) || __result is null || !submittedBuilds.TryAdd(__result,new object())) return;
        Grid2 cell = __1;
        int flip = (__4.X<0 ? 1 : 0) | (__4.Y<0 ? 2 : 0);
        link!.Submit(new("build",0,cell.x,cell.y,flip,__2.Id,__3));
    }
    static bool RouteHarvest(IHarvestable __0,Human __1)
    {
        if(!Replica || __0 is not ResourceSource node)return true;
        if(Mine(__1) && node.ReferenceId>0){
            link!.Submit(new("harvest",__1.ReferenceId,Target:node.ReferenceId));
            MoveNotice("Harvest sent");
        }
        return false;
    }
    static bool ApplyArea(Order o){
        if(o.Mode is <0 or >255 || !Enum.IsDefined((AreaOrderKind)o.Mode) ||
           o.X is < -1000000 or >1000000 || o.Y is < -1000000 or >1000000 ||
           o.Target is < -1000000 or >1000000 || o.Source is < -1000000 or >1000000 ||
           (Math.Abs(o.Target-o.X)+1)*(Math.Abs(o.Source-o.Y)+1)>4096)return false;
        var kind=(AreaOrderKind)o.Mode;
        if(kind==AreaOrderKind.Demolish && o.X==o.Target && o.Y==o.Source)return false;
        var own=GameManager.PlayerSubmarine;
        IGridSpace? space=o.Space switch{
            0=>own,-1=>World.Instance,
            >0=>GridBaseHandler.AllGridBases.Find(g=>g.PeekReferenceId==o.Space),
            _=>null
        };
        if(space is null || (bool)AccessTools.Method(typeof(AreaOrder),"OnPlayerGrid").Invoke(null,[kind])! &&
            !ReferenceEquals(space,own))return false;
        var drag=new GridDrag();
        drag.Begin(space,new Grid2(o.X,o.Y));
        drag.Extend(new Grid2((int)o.Target,(int)o.Source));
        if(space is GridBase grid && (grid.IsOutOfBounds(drag.Start) || grid.IsOutOfBounds(drag.End)))return false;
        AccessTools.Method(typeof(AreaOrder),"Order").Invoke(null,[kind,drag]);
        log($"Area {kind} processed from {o.X},{o.Y} to {o.Target},{o.Source}");
        return true;
    }
    static bool Apply(Order o,List<Human> crew)
    {
        var sub = GameManager.PlayerSubmarine;
        replay = true;
        try
        {
            if(link?.Streaming==true && o.Kind is "build-result" or "trade-result" or "demolish-result" or "area-result" or "station-result"){
                if(o.Kind=="trade-result" && o.Mode==1)TradePanel.Instance.OnButtonPressedClear();
                MoveNotice(o.Kind switch {
                    "area-result"=>o.Mode==1?"Selection processed":"Order refused. Check area and grid.",
                    "station-result"=>o.Mode==1?"Station order processed":"Station unavailable",
                    "trade-result"=>o.Mode==1?"Trade complete":"Trade refused. Check stock, storage and prices.",
                    "build-result"=>o.Mode==1?"Blueprint accepted":"Build refused. Check placement and materials.",
                    _=>o.Mode==1?"Demolition accepted":"Demolition refused"
                });
                return false;
            }
            if(link?.Persistent==true && o.Kind=="area")return ApplyArea(o);
            if(link?.Persistent==true && o.Kind=="station"){
                var worker=crew.Find(h=>h.ReferenceId==o.Person && h.IsAlive);
                log($"Return to station requested for {o.Person}");
                if(worker is null || sub is null || worker.IsTooTiredToWake)return false;
                if(worker.AssignedStation is {} device && ReferenceEquals(device.Parent,sub) && !device.IsUnderWaterForUse){
                    AccessTools.Method(typeof(ShipEditor),"SendToStation").Invoke(null,[worker,device]);
                    return true;
                }
                if(sub.IsAboard(worker) || !sub.HasStowPoint)return false;
                move.Invoke(worker,[sub,(Grid2)sub.StowPoints[0].LocalGridCoord,false]);
                return worker.IsOnMoveOrder;
            }
            if(link?.Persistent==true && o.Kind=="stow-all"){
                var loose=Cargo(sub).Values.Where(i=>i.StoredParent is null && ReferenceEquals(i.Parent,sub)).ToArray();
                foreach(var item in loose)item.TryStow();
                log($"Stow All requested for {loose.Length} loose stacks");
                return false;
            }
            if(link?.Persistent==true && o.Kind=="trade")return TradeOnHost(o.Trade,sub);
            if(link?.Persistent==true && o.Kind=="demolish"){
                if(Objects().FirstOrDefault(t=>t.ReferenceId==o.Target) is not Structure structureToRemove ||
                    structureToRemove.DefId!=o.Def || !ReferenceEquals(structureToRemove.Parent,sub))return false;
                var removed=demolish.Invoke(null,[structureToRemove]) is true;
                log($"Demolish {o.Target} accepted {removed}");
                nextStock=0;
                return removed;
            }
            if(o.Kind=="hire-result" && link?.Streaming==true){
                MoveNotice(o.Mode==1?"Crew hired. Updating roster.":"Hire refused. Check offer and funds.");
                return false;
            }
            if(o.Kind=="hire" && link?.Persistent==true){
                var candidate=Objects().OfType<Human>().FirstOrDefault(h=>h.ReferenceId==o.Target);
                if(candidate is null || candidate.IsDead || candidate.IsWorker ||
                   !HirePanelHelper.OffersForHire(candidate))return false;
                var offer=HirePanelHelper.HireOffer(candidate);
                if(offer.Price!=o.Mode || offer.PortId!=o.Source || offer.VesselId!=o.Person ||
                   offer.Price<0 || GameManager.Instance.Currency<offer.Price ||
                   !HirePanelHelper.OfferStands(offer))return false;
                var result=HirePanelHelper.Hire(offer);
                log($"Hire {o.Target} price {offer.Price} result {result.Refusal} funds {GameManager.Instance.Currency}");
                return result.Done;
            }
            if(o.Kind=="harvest-result" && link?.Streaming==true){
                MoveNotice(o.Mode==1?"Harvest accepted":"Harvest refused. Check tools and availability.");
                return false;
            }
            if(o.Kind=="harvest" && link?.Persistent==true && o.Target>0){
                var worker=crew.Find(h=>h.ReferenceId==o.Person && h.IsAlive);
                var node=TerrainManager.Features.Find(n=>n.ReferenceId==o.Target && !n.IsDestroying);
                if(worker is null || node is null || node.Task!=null || worker.State==AgentState.Sleep ||
                   (!node.ToolNeed.IsNone && (RequiredTools.For(node) is not {} tool || !RequiredTools.Has(worker,tool))))return false;
                worker.Task?.Cancel();
                HarvestTask.Create(node,worker);
                return worker.Task is HarvestTask;
            }
            if(o.Kind=="sleep-result" && link?.Streaming==true){
                MoveNotice(o.Mode==1?"Sleep accepted or already resting":"No available bed or rest spot");
                return false;
            }
            if(o.Kind=="move-result" && link?.Streaming==true){
                MoveNotice(o.Mode==1?"Move accepted":"Move refused by server");
                return false;
            }
            if (o.Kind=="clamps") return ApplyClamps(o);
            if(link?.Persistent==true){
                if(o.Kind=="sleep")return RestOrder(o,crew);
                if(o.Kind=="winch"){ApplyWinch(o);return false;}
                if(o.Kind=="operate-helm"){AssignHelm(o,crew);return false;}
                if(ApplyIntent(o,sub))return false;
            }
            if(link?.Streaming==true && o.Kind is ("build" or "move"))return false;
            if (o.Kind=="helm" && o.Mode is >= -1 and <= 1)
            {
                if(dedicated && !sub.HasHelmsman)return false;
                steeringWorker=sub.Helm?.Operator?.ReferenceId??0;
                remoteDirection=o.Mode;
                expires=Environment.TickCount64+350;
                return true;
            }
            if (o.Kind=="ballast" && float.IsFinite(o.Angle) && Math.Abs(o.Angle)<=sub.MaxBallastWaterWeight && sub.HasHelmsman)
            {
                ballast.Invoke(sub,[o.Angle]);
                return true;
            }
            if (o.Kind=="bridge" && Enum.IsDefined((BridgeOrder)o.Mode))
            {
                sub.ReceiveBridgeOrder((BridgeOrder)o.Mode);
                return true;
            }
            if (o.X is < -4096 or > 4096 || o.Y is < -4096 or > 4096) return false;
            var cell = new Grid2(o.X,o.Y);
            if (o.Kind=="move" && o.Mode is 0 or 1)
            {
                var person=crew.Find(h=>h.ReferenceId==o.Person);
                if(person is null || person.IsTooTiredToWake)return false;
                GridBase? grid=sub;
                if(o.Target!=0){
                    if(link?.Persistent!=true)return false;
                    grid=o.Target==-1?null:GridBaseHandler.AllGridBases.Find(g=>g.PeekReferenceId==o.Target);
                    if(grid is null && o.Target!=-1)return false;
                }
                if(grid is not null && grid.IsOutOfBounds(cell))return false;
                if(link?.Persistent==true && ReferenceEquals(grid,sub) && person.OnPlayerVessel &&
                   sub.IsValidWalkable(cell)){
                    var nav=VesselNav.OnMainThread(sub,person.AllowedCells);
                    var start=sub.AsLocalPosition(person.WorldPosition);
                    if(!nav.CanOccupy(cell) || !sub.IsWalkReachable(ref nav,start,cell)){
                        var top=new Grid2(cell.x,cell.y+1);
                        if(sub.IsOutOfBounds(top) || !sub.IsValidWalkable(top) ||
                            !nav.CanOccupy(top) || !sub.IsWalkReachable(ref nav,start,top)){
                            log($"Move unreachable for {o.Person} cell {cell.x},{cell.y}");
                            return false;
                        }
                        cell=top;
                    }
                }
                // ResolveClick already chose a standable cell or a ladder. Let
                // Torpedia validate tether, path and reachability for the worker.
                move.Invoke(person,[grid,cell,o.Mode==1]);
                if(link?.Persistent==true)log($"Move received for {o.Person} grid {o.Target} cell {o.X},{o.Y} resolved {cell.x},{cell.y} task {person.Task?.GetType().Name}");
                if(link?.Persistent==true)return person.IsOnMoveOrder || person.Task?.GetType().Name=="MoveToTask";
                return true;
            }
            if (sub.IsOutOfBounds(cell)) return false;
            if (o.Kind=="build" && o.Mode is >=0 and <=3 && o.Def is {Length: >0 and <=128}
                && float.IsFinite(o.Angle) && Math.Abs(o.Angle)<=360 &&
                Torpedia.App.GameBoot.Defs.TryFind<ThingDef>(o.Def,out var def) &&
                def is StructureDef structure && structure.CanBuild(cell,sub,o.Angle).CanBuild &&
                ConstructionButton.AffordResult(structure).CanBuild)
            {
                var scale = new float2((o.Mode&1)==0?1:-1,(o.Mode&2)==0?1:-1);
                var built=ThingCreator.Build(sub,cell,structure,o.Angle,scale);
                if(link?.Persistent==true)log($"Build {structure.Id} at {cell.x},{cell.y} accepted {built is not null}");
                nextStock=0;
                return built is not null;
            }
            return false;
        }
        finally { replay=false; }
    }
}
