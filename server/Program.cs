using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;

if(args.Length is <1 or >3 || args[0]=="--help")
{
    Console.WriteLine("Watchmates.Server.exe <path-to-TorpediaML.exe> [local-IPv4] [port]");
    Console.WriteLine("Defaults to 127.0.0.1:47381. Graphics required. No automatic port forwarding.");
    return args.Contains("--help")?0:2;
}
var loader=Path.GetFullPath(args[0]);
var port=47381;
if(!File.Exists(loader) || !Path.GetFileName(loader).Equals("TorpediaML.exe",StringComparison.OrdinalIgnoreCase)
    || !IPAddress.TryParse(args.Length>=2?args[1]:"127.0.0.1",out var address)
    || address.AddressFamily!=AddressFamily.InterNetwork || address.Equals(IPAddress.Any)
    || (args.Length==3 && !int.TryParse(args[2],out port)) || port is <1024 or >65535)
{
    Console.Error.WriteLine("Provide TorpediaML.exe, a specific local IPv4 and port 1024-65535.");
    return 2;
}
if(Process.GetProcessesByName("Torpedia").Length>0 || Process.GetProcessesByName("TorpediaML").Length>0)
{
    Console.Error.WriteLine("Torpedia is already running. Use a separate host or close the game first.");
    return 2;
}
var id=Guid.NewGuid().ToString("N");
using var pipe=new NamedPipeServerStream("Watchmates-"+id,PipeDirection.In,1,
    PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
var start=new ProcessStartInfo(loader){WorkingDirectory=Path.GetDirectoryName(loader)!,UseShellExecute=false};
start.Environment["WATCHMATES_SERVER"]=id;
start.Environment["WATCHMATES_BIND"]=address.ToString();
start.Environment["WATCHMATES_PORT"]=port.ToString();
Console.WriteLine($"Starting Torpedia on {address}:{port}. Keep the invite private.");
Console.WriteLine("Closing this console only ends monitoring. Save and exit Torpedia to stop hosting.");
using var process=Process.Start(start)!;
using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));
try { await pipe.WaitForConnectionAsync(timeout.Token); }
catch(OperationCanceledException) {
    Console.Error.WriteLine("No server handshake. Check the enabled Watchmates build and TorpediaML.log.");
    return 1;
}
using var reader=new StreamReader(pipe);
while(await reader.ReadLineAsync() is string line)
{
    Console.WriteLine(line);
    if(line.StartsWith("Stopped.")) return 1;
}
Console.WriteLine("Server connection closed.");
return 0;
