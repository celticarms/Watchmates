using Brutal.Numerics;
using Torpedia;

namespace Watchmates;

// Optional two-client layout. Use the initial window bounds so this works
// on a secondary monitor as well. No permanent display setting changes.
internal static class WindowFocus
{
    static string? readyEvent;
    internal static void Configure(Action<string> log)
    {
        if(!Enabled)return;
        Torpedia.App.DisplayModeController.ForcedMode=DisplayMode.Windowed;
        var side=Environment.GetEnvironmentVariable("WM_WINDOW_SIDE");
        if(side is not ("left" or "right"))return;
        readyEvent=Environment.GetEnvironmentVariable("WM_READY_EVENT");
        // The game reads its default settings before mods start. Redirect all
        // subsequent reads and writes, including Game.Dispose, for this side.
        var paths=typeof(Human).Assembly.GetType("Torpedia.Defines+Paths",true)!;
        var field=HarmonyLib.AccessTools.Field(paths,"Settings");
        ref var path=ref HarmonyLib.AccessTools.StaticFieldRefAccess<string>(field)();
        var local=Path.Combine(Path.GetDirectoryName(path)!,$"settings.watchmates-{side}.ini");
        if(!File.Exists(local) && File.Exists(path))File.Copy(path,local);
        path=local;
        if(File.Exists(local))GameSettings.Current.LoadFromFile();
        log($"Windowed settings isolated for {side}.");
    }

    internal static void Joined()
    {
        if(!OperatingSystem.IsWindows() || readyEvent==null)return;
        var name=readyEvent;
        readyEvent=null;
        if(!name.StartsWith("Watchmates.Join.",StringComparison.Ordinal))return;
        try{
            using var signal=EventWaitHandle.OpenExisting(name);
            signal.Set();
        }catch(WaitHandleCannotBeOpenedException){ /* launcher closed */ }
    }
    static bool placed;
    internal static bool Enabled => OperatingSystem.IsWindows() &&
        Environment.GetEnvironmentVariable("WM_WINDOWED")=="1";

    internal static void Place()
    {
        if(placed || !Enabled)return;
        var side=Environment.GetEnvironmentVariable("WM_WINDOW_SIDE");
        if(side is not ("left" or "right")){placed=true;return;}
        var window=Torpedia.App.Game.Instance.Window.Context.Window;
        if(!window.IsFocused)return;
        var size=window.Size;
        if(size.X<=0 || size.Y<=0)return;
        placed=true;
        var pos=window.Position;
        int width=size.X/2-10;
        if(width<960)return;
        window.Size=new int2(width,Math.Min(size.Y,Math.Max(720,width*9/16)));
        window.Position=new int2(pos.X+(side=="right"?size.X-width:0),pos.Y);
    }
}
