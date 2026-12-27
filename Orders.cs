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
    static Blueprint? last;
    static void HookOrders()
    {
        var harmony = new Harmony("watchmates.orders");
        void Hook(MethodInfo method,string name) =>
            harmony.Patch(method,postfix:new HarmonyMethod(typeof(Mod),name));
        HookHelm(harmony);
        Hook(move,nameof(Moved));
        Hook(AccessTools.Method(typeof(Submarine),"ReceiveBridgeOrder",[typeof(BridgeOrder)]),nameof(Bridge));
        foreach(var method in typeof(ThingCreator).GetMethods().Where(m=>m.Name=="Build" && m.ReturnType==typeof(Blueprint)))
            Hook(method,method.GetParameters().Length==5 ? nameof(Placed) : nameof(Transformed));
    }
    static bool Local(GridBase grid) => !replay && link != null && vessel != null &&
        ReferenceEquals(grid,vessel) && ReferenceEquals(grid,GameManager.PlayerSubmarine);
    static void Moved(Human __instance,GridBase __0,Grid2 __1,bool __2)
    {
        if (Local(__0) && __instance.IsTripCrew && __instance.IsWorker)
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
        if (!Local(__0) || __result is null || ReferenceEquals(last,__result)) return;
        last = __result;
        Grid2 cell = __1;
        int flip = (__4.X<0 ? 1 : 0) | (__4.Y<0 ? 2 : 0);
        link!.Submit(new("build",0,cell.x,cell.y,flip,__2.Id,__3));
    }
    static bool Apply(Order o,List<Human> crew)
    {
        var sub = GameManager.PlayerSubmarine;
        replay = true;
        try
        {
            if (o.Kind=="helm" && o.Mode is >= -1 and <= 1)
            {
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
            if (sub.IsOutOfBounds(cell)) return false;
            if (o.Kind=="move" && o.Mode is 0 or 1)
            {
                var person=crew.Find(h=>h.ReferenceId==o.Person);
                if (person is null || !sub.IsValidDestination(cell)) return false;
                move.Invoke(person,[sub,cell,o.Mode==1]);
                return true;
            }
            if (o.Kind=="build" && o.Mode is >=0 and <=3 && o.Def is {Length: >0 and <=128}
                && float.IsFinite(o.Angle) && Math.Abs(o.Angle)<=360 &&
                Torpedia.App.GameBoot.Defs.TryFind<ThingDef>(o.Def,out var def) &&
                def is StructureDef structure && structure.CanBuild(cell,sub,o.Angle).CanBuild &&
                ConstructionButton.AffordResult(structure).CanBuild)
            {
                var scale = new float2((o.Mode&1)==0?1:-1,(o.Mode&2)==0?1:-1);
                return ThingCreator.Build(sub,cell,structure,o.Angle,scale) is not null;
            }
            return false;
        }
        finally { replay=false; }
    }
}


