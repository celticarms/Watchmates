using System.IO.Pipes;
using System.Net;
using System.Threading.Channels;
using Torpedia;

namespace Watchmates;

public sealed partial class Mod
{
    static bool dedicated, announced;
    static int serverPort;
    static GameSpeed? resumeSpeed;
    static string lastStatus="";
    static readonly Channel<string> messages=Channel.CreateBounded<string>(64);
    static void Report(string text)=>messages.Writer.TryWrite(text);

    static void StartDedicated()
    {
        var id=Environment.GetEnvironmentVariable("WATCHMATES_SERVER");
        if(!Guid.TryParseExact(id,"N",out _)) return;
        dedicated=true;
        try
        {
            var pipe=new NamedPipeClientStream(".","Watchmates-"+id,PipeDirection.Out,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            try { pipe.Connect(2000); } catch { pipe.Dispose(); throw; }
            _=Task.Run(async ()=>{
                try {
                    using var writer=new StreamWriter(pipe){AutoFlush=true};
                    await foreach(var line in messages.Reader.ReadAllAsync())
                        await writer.WriteLineAsync(line);
                } catch(IOException) { messages.Writer.TryComplete(); }
            });
            var address=IPAddress.Parse(Environment.GetEnvironmentVariable("WATCHMATES_BIND")!);
            serverPort=int.Parse(Environment.GetEnvironmentVariable("WATCHMATES_PORT")!);
            if(address.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork ||
               serverPort is <1024 or >65535 || address.Equals(IPAddress.Any))
                throw new ArgumentException("Invalid listen address or port.");
            link=Link.Start(Invite.Create(address,serverPort) with {Dedicated=true},null,log);
            Report("Starting dedicated listener. Load a matching test save in Torpedia.");
        }
        catch(Exception ex) { Stop(ex.Message); }
    }

    static void ReportServer()
    {
        if(link!.LanCode=="" ) return;
        if(!announced) {
            Report("Private invite: "+link.LanCode);
            announced=true;
        }
        var status=$"{link.Count}/8 connected, {link.Players} in world | {GameManager.GameState} | {GameManager.GameSpeed}";
        if(status!=lastStatus) { Report(status); lastStatus=status; }
    }

    static void UpdateServerPause(int players)
    {
        if(players==0)
        {
            if(GameManager.GameState==GameState.Running && GameManager.GameSpeed!=GameSpeed.Paused)
            {
                resumeSpeed=GameManager.GameSpeed;
                GameManager.GameSpeed=GameSpeed.Paused;
            }
        }
        else if(resumeSpeed is GameSpeed previous)
        {
            if(GameManager.GameSpeed==GameSpeed.Paused) GameManager.GameSpeed=previous;
            resumeSpeed=null;
        }
    }
}
