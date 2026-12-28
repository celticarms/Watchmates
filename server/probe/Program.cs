using System.Reflection;
using HarmonyLib;

// Run from the source root against local, privately extracted game assemblies.
var refs=Path.GetFullPath("refs");
AppDomain.CurrentDomain.AssemblyResolve+=(_,e)=>{
    var file=Path.Combine(refs,new AssemblyName(e.Name).Name+".dll");
    return File.Exists(file)?Assembly.LoadFrom(file):null;
};
var asm=Assembly.LoadFrom(Path.Combine(refs,"Torpedia.dll"));
Console.WriteLine(asm.FullName);
if(asm.GetName().Version?.ToString()!=SupportedGame.Version) throw new NotSupportedException("Review startup sequence for this build first.");
if(args.Contains("--host"))return await HostTest.Run(asm);
Type Find(string name)=>asm.GetType("Torpedia."+name,true);
var game=Find("App.Game");
var harmony=new Harmony("watchmates.batchprobe");
void Prefix(string type,string method,string handler) =>
    harmony.Patch(AccessTools.Method(Find(type),method),prefix:new HarmonyMethod(typeof(Guard),handler));
// Isolate startup from user settings, worker threads and native window creation.
Prefix("App.WindowSystem","Initialize",nameof(Guard.Window));
Prefix("App.Boot","Prestart",nameof(Guard.Skip));
Prefix("GameSettings","Initialize",nameof(Guard.Skip));
var instance=Activator.CreateInstance(game,true);
game.GetField("BatchMode").SetValue(null,true);
Find("GameManager").GetProperty("BatchMode").SetValue(null,true);
Console.WriteLine($"App.Game.BatchMode={game.GetField("BatchMode").GetValue(null)}, GameManager.BatchMode={Find("GameManager").GetProperty("BatchMode").GetValue(null)}");
try {game.GetMethod("Initialize").Invoke(instance,null);}
catch(TargetInvocationException e) when(e.InnerException is WindowRequested){
    Console.WriteLine("WindowSystem.Initialize requested with both flags set. Stopped before native window creation.");
    return 0;
}
Console.WriteLine("Initialization returned without the expected window call. Investigate before running a world.");
return 1;

class WindowRequested:Exception {}
static class Guard {
    public static bool Skip()=>false;
    public static void Window()=>throw new WindowRequested();
}

