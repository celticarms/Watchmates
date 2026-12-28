using Torpedia;
using Torpedia.InputSystem;
using HarmonyLib;

namespace Watchmates;

public sealed partial class Mod
{
    static readonly System.Reflection.MethodInfo ballast =
        AccessTools.Method(typeof(Submarine),"ChangeBallast",[typeof(float)]);
    static int remoteDirection, localDirection, sent;
    static long expires;
    static long steeringWorker;
    static void ApplyHelm(Submarine ship,float throttle,Human? driver,bool inPosition,bool assigned)
    {
        ship.Throttle=throttle;
        if(ship.Helm is not {} helm)return;
        helm.Operator=driver!;
        helm.IsOperatorInPosition=driver is not null && inPosition;
        helmAssigned=assigned;
        if(assigned || helm.IsOperated)requestedAt=0;
    }
    static long nextHelmRefresh;
    static int hudDirection;
    static long hudHeld;
    static float delta;
    static long requestedAt;
    static bool helmAssigned;
    static string HelmStatus=>GameManager.PlayerSubmarine?.HasHelmsman==true?"Helm operating":
        helmAssigned?"Helm assigned":requestedAt==0?"":Environment.TickCount64-requestedAt<3000?
        "Helm requested":Environment.TickCount64-requestedAt<7000?"Helm not assigned":"";

    static bool RequestOperator(Device __instance,Human __0)
    {
        if(!Replica || __instance is not Helm || !ReferenceEquals(__instance,GameManager.PlayerSubmarine?.Helm))
            return true;
        if(!Mine(__0))return false;
        link!.Submit(new("operate-helm",__0.ReferenceId,Target:__instance.ReferenceId));
        requestedAt=Environment.TickCount64;
        return false;
    }
    static void AssignHelm(Order order,List<Human> crew)
    {
        var helm=GameManager.PlayerSubmarine?.Helm;
        if(helm is null || helm.ReferenceId!=order.Target || helm.IsDestroying ||
           helm.IsDisabledByDamage || helm.IsFloodedOut || helm.IsManned)return;
        var person=crew.Find(h=>h.OnPlayerVessel && h.IsAlive &&
            (order.Person==0 || h.ReferenceId==order.Person));
        if(person is null)return;
        person.ClearMoveOrder();
        helm.StartOperating(person);
        log($"Helm order received for worker {person.ReferenceId}, task {person.Task?.GetType().Name}");
    }

    static void HookHelm(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(Device),"StartOperating",[typeof(Human)]),
            prefix:new HarmonyMethod(typeof(Mod),nameof(RequestOperator)));
        harmony.Patch(AccessTools.Method(typeof(Submarine),"UpdateThrottleInput"),
            prefix:new HarmonyMethod(typeof(Mod),nameof(BeforeThrottle)),
            finalizer:new HarmonyMethod(typeof(Mod),nameof(AfterThrottle)));
        harmony.Patch(ballast,postfix:new HarmonyMethod(typeof(Mod),nameof(BallastChanged)));
    }

    static void BallastChanged(Submarine __instance,float __0)
    {
        if (Local(__instance)) delta+=__0;
    }
    // Ownership reserves the seat, not the task. Release manual overrides
    // without interrupting normal AI jobs, meals, sleep or medical recovery.
    static void ReturnOfflineCrew(List<Human> crew)
    {
        var helm=GameManager.PlayerSubmarine?.Helm;
        foreach(var h in crew){
            if(!link!.OfflineOwner(h.ReferenceId))continue;
            if(h.IsOnMoveOrder)h.ClearMoveOrder();
            if(!ReferenceEquals(helm?.Operator,h))continue;
            remoteDirection=0;
            expires=0;
            steeringWorker=0;
            if(h.Task?.GetType().Name=="OperateTask"){
                h.Task.Cancel();
                log($"Released helm for offline worker {h.ReferenceId}");
            }
        }
    }

    static void SendHelm()
    {
        // Replicas skip the local simulation, including GridTickManager.Update.
        // Read the configured bindings from the render loop instead.
        if(link?.Streaming==true){
            if(link.Character==0 || GameManager.PlayerSubmarine is not {HasHelmsman:true} ship ||
               ship.Helm?.Operator?.ReferenceId!=link.Character){
                sent=localDirection=hudDirection=0;delta=0;return;
            }
            localDirection=(Controls.MoveRight.IsDown?1:0)-(Controls.MoveLeft.IsDown?1:0);
            if(Environment.TickCount64-hudHeld<100 && hudDirection!=0)localDirection=hudDirection;
        }
        // Changes and release are immediate. Refresh held input well inside
        // the server's 350 ms expiry without filling the reliable stream.
        long now=Environment.TickCount64;
        if(localDirection!=sent || (localDirection!=0 && now>=nextHelmRefresh)){
            link!.Submit(new("helm",Mode:localDirection));
            nextHelmRefresh=now+80;
        }
        sent=localDirection;
        if (delta!=0) link!.Submit(new("ballast",Angle:delta));
        delta=0;
    }

    // Lend only the throttle routine the remote direction. Local keys take priority.
    static void BeforeThrottle(Submarine __instance,out int __state)
    {
        __state=0;
        if (!Local(__instance)) return;
        if(dedicated && (!__instance.HasHelmsman || __instance.Helm?.Operator?.ReferenceId!=steeringWorker)){
            remoteDirection=0;
            expires=0;
        }
        bool right=Controls.MoveRight.IsDown, left=Controls.MoveLeft.IsDown;
        localDirection=(right?1:0)-(left?1:0);
        if (right || left || Environment.TickCount64>=expires) return;
        __state=remoteDirection;
        if (__state==1) Controls.MoveRight.IsDown=true;
        if (__state==-1) Controls.MoveLeft.IsDown=true;
    }
    static void AfterThrottle(int __state)
    {
        if (__state==1) Controls.MoveRight.IsDown=false;
        if (__state==-1) Controls.MoveLeft.IsDown=false;
    }
}
