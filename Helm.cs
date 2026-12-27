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
    static float delta;

    static void HookHelm(Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(Submarine),"UpdateThrottleInput"),
            prefix:new HarmonyMethod(typeof(Mod),nameof(BeforeThrottle)),
            finalizer:new HarmonyMethod(typeof(Mod),nameof(AfterThrottle)));
        harmony.Patch(ballast,postfix:new HarmonyMethod(typeof(Mod),nameof(BallastChanged)));
    }

    static void BallastChanged(Submarine __instance,float __0)
    {
        if (Local(__instance)) delta+=__0;
    }
    static void SendHelm()
    {
        if (localDirection!=0 || sent!=0) link!.Submit(new("helm",Mode:localDirection));
        sent=localDirection;
        if (delta!=0) link!.Submit(new("ballast",Angle:delta));
        delta=0;
    }

    // Lend only the throttle routine the remote direction. Local keys take priority.
    static void BeforeThrottle(Submarine __instance,out int __state)
    {
        __state=0;
        if (!Local(__instance)) return;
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
