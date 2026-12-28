using Brutal.Numerics;
using Torpedia;

namespace Watchmates;

// Optional two-client layout. Use the initial window bounds so this works
// on a secondary monitor as well. No permanent display setting changes.
internal static class WindowFocus
{
    static bool placed;
    internal static bool Enabled => OperatingSystem.IsWindows() &&
        Environment.GetEnvironmentVariable("WM_WINDOWED")=="1";

    internal static void Place()
    {
        if(placed || !Enabled)return;
        var side=Environment.GetEnvironmentVariable("WM_WINDOW_SIDE");
        if(side is not ("left" or "right")){placed=true;return;}
        var window=Torpedia.App.Game.Instance.Window.Context.Window;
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
