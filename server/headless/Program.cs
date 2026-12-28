using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using HarmonyLib;

if (args.Length < 3 || args.Length > 6 || (args.Length > 3 && args[3] is not ("--frames" or "--join-test" or "--inventory-test" or "--self-test" or "--serve" or "--create-crew"))) { Console.WriteLine("Headless <refs> <game directory> <save> [--create-crew output | --frames count | --join-test | --inventory-test | --self-test | --serve [ip] [port]]"); return 2; }
var refs = Path.GetFullPath(args[0]);
var gameDir = Path.GetFullPath(args[1]);
var original = Directory.GetCurrentDirectory();
args[2]=Path.GetFullPath(args[2]);
var root = Directory.CreateTempSubdirectory("WM-world-").FullName;
try
{
    var file = Path.Combine(root, "Saves", "Test", "world.save");
    if(args.Length==5 && args[3]=="--create-crew")args[4]=Path.GetFullPath(args[4]);
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    var persistent = args.Length>3 && args[3]=="--serve" ? Environment.GetEnvironmentVariable("WM_STATE") : null;
    if (args.Length>3 && args[3]=="--serve" && string.IsNullOrWhiteSpace(persistent))persistent=args[2]+".watchmates";
    if (!string.IsNullOrEmpty(persistent)) {
        persistent=Path.GetFullPath(persistent);
        if (string.Equals(persistent,args[2],StringComparison.OrdinalIgnoreCase) || string.Equals(persistent+".previous",args[2],StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Keep the seed save separate.");
        Environment.SetEnvironmentVariable("WM_STATE",persistent);
    }
    File.Copy(File.Exists(persistent)?persistent:args[2],file);
    Directory.SetCurrentDirectory(root);
    AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", Path.TrimEndingDirectorySeparator(gameDir) + Path.DirectorySeparatorChar);
    AssemblyLoadContext.Default.Resolving += (_, name) =>
    {
        var path = Path.Combine(refs, name.Name + ".dll");
        return File.Exists(path) ? Assembly.LoadFrom(path) : null;
    };
    AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
    {
        if (Path.GetFileNameWithoutExtension(name).ToLowerInvariant() is "box2d" or "imgui" or "stb")
            {
            var stem = Path.GetFileNameWithoutExtension(name).ToLowerInvariant();
            return NativeLibrary.Load(Path.Combine(gameDir, OperatingSystem.IsLinux() ? $"lib{stem}.so" : stem + ".dll"));
        }
        return IntPtr.Zero;
    };
    var asm = Assembly.LoadFrom(Path.Combine(refs, "Torpedia.dll"));
    if (asm.GetName().Version?.ToString() != SupportedGame.Version) throw new NotSupportedException(asm.FullName);
    Type T(string name) => asm.GetType("Torpedia." + name, true);
    // Redirect the game paths before initializing settings, content or simulation managers.
    var paths = T("Defines+Paths");
    foreach (var f in paths.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.FieldType == typeof(string) && !f.IsLiteral && f.Name is not ("Content" or "Data")))
    {
        ref var path = ref AccessTools.StaticFieldRefAccess<string>(f)();
        path = Path.Combine(root, f.Name switch
        {
            "LocalData" => "",
            "Settings" => "settings.ini",
            "ModManifest" => "ModManifest.toml",
            "WindowLayout" => "windows2.ini",
            "WindowLayoutVersionOne" => "windows.ini",
            "DevUi" => "DevUi.xml",
            "PipelineCache" => "PipelineCache.bin",
            _ => f.Name
        });
        if (!Path.HasExtension(path)) Directory.CreateDirectory(path);
    }
    Console.WriteLine("Isolated data " + root);
    var h = new Harmony("watchmates.headless");
    // Even a single-vCPU host needs spare continuations for TLS and the native exporter.
    ThreadPool.GetMinThreads(out int workers, out int io);
    ThreadPool.SetMinThreads(Math.Max(8, workers), io);
    var export = AccessTools.Method(T("CompressedGameSave+CompressThread"), "Work");
    if (export?.ReturnType != typeof(Task) || export.GetParameters().Length != 0)
        throw new MissingMethodException("Unknown Torpedia checkpoint exporter");
    h.Patch(export, prefix: new HarmonyMethod(typeof(Guard), nameof(Guard.Export)));
    void Patch(string key, string handler = "Skip")
    {
        int split = key.LastIndexOf('.');
        var type = T(key[..split]);
        var name = key[(split + 1)..];
        var methods = AccessTools.GetDeclaredMethods(type).Where(m => m.Name == name).ToArray();
        if (methods.Length == 0) throw new MissingMethodException(key);
        foreach (var method in methods)
            h.Patch(method, prefix: new HarmonyMethod(typeof(Guard), handler));
    }
    object Call(string type, string method, object target = null, params object[] a) => AccessTools.Method(T(type), method).Invoke(target, a);
    var g = T("App.Game");
    var gm = T("GameManager");
    g.GetField("BatchMode").SetValue(null, true);
    gm.GetProperty("BatchMode").SetValue(null, true);
    if (OperatingSystem.IsLinux())
    {
        Patch("BatchConsole.SetTitle");
        Patch("Ui.ImGuiNatives.Prelink");
    }
    Patch("App.WindowSystem.Initialize", "Block");
    Patch("App.Game.RenderFrame", "Block");
    foreach (var m in new[] { "Rendering.Camera2D.GetScreenWorldBounds", "Rendering.WorkEffects.Tick", "Rendering.EatEffects.Tick", "PickFixtures.SyncAll", "GameSettings.Apply", "App.PowerPlan.Apply", "App.JitWarmup.BeginWorld", "Rendering.ShaderCache.EndLoad", "ConstructionPanel.PrimeThumbnails", "XmlSaveLoad.ShowLoadingScreen", "GameSettings.WriteToFile" }) Patch(m);
    Patch("PhysicsManager.StepOnce", "Physics");
    Patch("Human.OnHumanTick", "Crew");
    var game = Activator.CreateInstance(g);
    Call("App.Boot", "Prestart");
    Call("App.Game", "RegisterManagers", game);
    T("HexSphereBehaviour").GetProperty("Instance").SetValue(null, Activator.CreateInstance(T("HexSphereBehaviour")));
    Call("GameSettings", "Initialize");
    // World placement reads camera coordinates. No native window or render context is supplied.
    T("CameraController").GetField("MainCamera").SetValue(null, T("Rendering.Camera2D").GetConstructors().Single().Invoke([null, null]));
    foreach (var method in new[] { "Initialise", "Start" })
        foreach (var name in new[] { "ThingTick", "Physics", "FixedTick", "GridTick", "TargetingTick" })
        {
            var manager = g.GetProperty(name).GetValue(game);
            Call("ManagerBase", method, manager);
        }
    Console.WriteLine("Loading content");
    Call("App.GameBoot", "Load");
    Call("XmlSaveLoad", "EndWarm");
    if(args.Length==4 && args[3]=="--join-test") Guard.Receive(file);
    Console.WriteLine("Loading world");
    var save = Activator.CreateInstance(T("CompressedGameSave"), new FileInfo(file));
    Call("XmlSaveLoad", "ProcessLoad", null, save, Activator.CreateInstance(T("ImguiMode")));
    var flush = AccessTools.Method(T("App.TaskHelper"), "FlushNextFrameQueue").CreateDelegate<Action>();
    var advance = AccessTools.Method(T("GameTime"), "AdvanceFrame").CreateDelegate<Action<float>>();
    var step = AccessTools.Method(g, "StepWorld").CreateDelegate<Action<double>>(game);
    int result = Guard.Run(args, () =>
    {
        flush();
        Guard.Flush();
        advance(1f / 60);
        step(1d / 60);
    });
    using var process = System.Diagnostics.Process.GetCurrentProcess();
    var graphics = process.Modules.Cast<System.Diagnostics.ProcessModule>()
        .Where(m => new[] { "glfw3.dll", "VulkanEx.dll", "vulkan-1.dll", "opengl32.dll" }.Contains(m.ModuleName, StringComparer.OrdinalIgnoreCase)).ToArray();
    if (OperatingSystem.IsLinux())
    {
        var maps = File.ReadAllLines("/proc/self/maps");
        foreach (var stem in new[] { "/libglfw", "/libvulkan", "/libGL.so", "/libGLX", "/libEGL", "/libOpenGL" })
            if (maps.Any(line => line.Contains(stem, StringComparison.OrdinalIgnoreCase)))
                throw new Exception("Graphics library detected: " + stem);
        if (!maps.Any(line => line.EndsWith("/libbox2d.so")))
            throw new Exception("The Linux physics library was not loaded.");
        Console.WriteLine($"PASS Linux native physics, peak resident memory {process.PeakWorkingSet64 / 1048576} MiB");
    }
    if (graphics.Length != 0 || process.MainWindowHandle != IntPtr.Zero || g.GetProperty("Render", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(game) != null)
        throw new Exception("Graphics detected.");
    Console.WriteLine("PASS no main window, renderer, GLFW, Vulkan or OpenGL detected");
    return result;
}
catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException()); return 1; }
finally
{
    Directory.SetCurrentDirectory(original);
    // Only this invocation creates and owns this random temporary profile.
    try { Directory.Delete(root, true); }
    catch (IOException) { Console.Error.WriteLine("Temporary profile retained: " + root); }
    catch (UnauthorizedAccessException) { Console.Error.WriteLine("Temporary profile retained: " + root); }
}
static class Guard
{
    [ThreadStatic] static bool exporting;
    // Work owns a captured snapshot. Its initial await can finish synchronously,
    // so dispatch the entire method before any ZIP or file work can start.
    public static bool Export(object __instance, MethodBase __originalMethod, ref Task __result)
    {
        if (exporting) return true;
        __result = Task.Factory.StartNew(() => {
            exporting = true;
            try { return (Task)__originalMethod.Invoke(__instance, null)!; }
            finally { exporting = false; }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
        return false;
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public static void Receive(string file)=>Watchmates.Mod.ReceiveWorld(file);
    public static void Flush()=>Torpedia.GameSave.CompleteInFlight();
    public static int Run(string[] args, Action step) => Watchmates.Mod.RunWorld(args, step);
    public static long physics, crew;
    public static void Physics() => physics++;
    public static void Crew() => crew++;
    public static bool Skip() => false;
    public static void Block(MethodBase __originalMethod) => throw new Exception("Graphics requested: " + __originalMethod);
}
