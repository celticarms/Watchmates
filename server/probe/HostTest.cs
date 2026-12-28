using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Reflection;

static class HostTest
{
    public static async Task<int> Run(Assembly asm)
    {
        var mod=Assembly.LoadFrom(Path.GetFullPath("mod/Code/Watchmates.dll")).GetType("Watchmates.Mod");
        object Call(string name,params object[] args)=>mod.GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,args);
        Call("InstallHooks");
        Console.WriteLine("PASS installed game hooks");
        var gm=asm.GetType("Torpedia.GameManager");
        var speed=gm.GetProperty("GameSpeed");
        speed.SetValue(null,Enum.Parse(speed.PropertyType,"Normal"));
        Call("UpdateServerPause",0);
        if(speed.GetValue(null).ToString()!="Paused")throw new Exception("Empty pause");
        Call("UpdateServerPause",1);
        if(speed.GetValue(null).ToString()!="Normal")throw new Exception("Resume");
        speed.SetValue(null,Enum.Parse(speed.PropertyType,"Paused"));
        Call("UpdateServerPause",0);
        Call("UpdateServerPause",1);
        if(speed.GetValue(null).ToString()!="Paused")throw new Exception("Manual pause");
        Console.WriteLine("PASS empty pause, resume and manual pause");
        using var socket=new TcpListener(IPAddress.Loopback,0);
        socket.Start();
        var port=((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        var id=Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable("WATCHMATES_SERVER",id);
        Environment.SetEnvironmentVariable("WATCHMATES_BIND","127.0.0.1");
        Environment.SetEnvironmentVariable("WATCHMATES_PORT",port.ToString());
        using var pipe=new NamedPipeServerStream("Watchmates-"+id,PipeDirection.In,1,
            PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        using var timeout=new CancellationTokenSource(8000);
        var connected=pipe.WaitForConnectionAsync(timeout.Token);
        Call("StartDedicated");
        await connected;
        using var reader=new StreamReader(pipe);
        var line=await reader.ReadLineAsync(timeout.Token);
        if(!line.StartsWith("Starting"))throw new Exception(line);
        var next=reader.ReadLineAsync(timeout.Token).AsTask();
        while(!next.IsCompleted) { Call("Frame"); await Task.Delay(60,timeout.Token); }
        var result=await next;
        if(!result.StartsWith("Private invite: WM4-"))throw new Exception(result);
        Call("Stop","test complete");
        Console.WriteLine("PASS server startup and private invite via local pipe");
        return 0;
    }
}
