using Brutal.ImGuiApi;
using Brutal.Numerics;
using System.Net;

namespace Watchmates;

public sealed partial class Mod
{
    static ImInputString? input,external;
    static string message="";
    static Task<(Settings Config,IPAddress? Gateway)>? starting;
    static bool autoMap=true;
    static void Menu()
    {
        ImGui.SetNextWindowPos(new float2(28,90),ImGuiCond.FirstUseEver);
        var show=ImGui.Begin("Watchmates | Direct IP",ImGuiWindowFlags.AlwaysAutoResize);
        try
        {
            if(!show)return;
            if(starting!=null)
            {
                if(!starting.IsCompleted){ImGui.Text("Preparing private invite...");return;}
                if(starting.IsCompletedSuccessfully)
                {
                    var host=starting.Result;
                    link=Link.Start(host.Config,host.Gateway,log);
                }
                else
                {
                    log(starting.Exception?.GetBaseException().Message??"Host setup failed.");
                    message="Could not start. Check your IPv4 connection.";
                }
                starting=null;
            }
            if(link!=null)
            {
                link.FlushLog();
                if(link.Error!=null)
                {
                    if(message!="Failed") log(link.Error);
                    message="Failed";
                    ImGui.Text(link.Error=="Session full."?"Session full.":"Connection failed. Check address and invite.");
                }
                else if(link.Host)
                {
                    ImGui.Text($"Hosting   {link.Count} / 8   |   {link.Address}:47381");
                    if(link.LanCode=="") ImGui.Text("Starting listener...");
                    else
                    {
                        ImGui.Text(link.Status);
                        if(link.InternetCode!="")
                        {
                            if(ImGui.Button("Copy Internet Code")) Copy(link.InternetCode);
                            ImGui.SameLine();
                        }
                        if(ImGui.Button("Copy LAN Code")) Copy(link.LanCode);
                        if(link.InternetCode=="" && ImGui.CollapsingHeader("Manual forwarding"))
                        {
                            ImGui.Text("Forward TCP 47381 to the address above.");
                            external??=new ImInputString(24,"");
                            ImGui.InputText("Public IPv4",external);
                            if(ImGui.Button("Copy Manual Code"))
                            {
                                if(IPAddress.TryParse(external.ToString().Trim(),out var ip) && Gateway.Public(ip))
                                    Copy(link.ManualCode(ip));
                                else message="Enter a public IPv4 address.";
                            }
                        }
                        if(message!="") ImGui.Text(message);
                        ImGui.Text("Share privately. Load matching test saves.");
                    }
                }
                else ImGui.Text(link.Connected?"Connected. Load the same test save.":"Connecting directly...");
                if(ImGui.Button("Leave Room")) Stop("Left room.");
                return;
            }
            ImGui.Checkbox("Temporary UPnP mapping (TCP 47381)",ref autoMap);
            if(ImGui.Button("Host Game"))
            {
                message="";
                bool map=autoMap;
                starting=Task.Run(()=>{
                    var path=Invite.Network();
                    return (Invite.Create(path.Local),map?path.Router:null);
                });
            }
            ImGui.Separator();
            input??=new ImInputString(144,"");
            ImGui.InputText("Join code",input,ImGuiInputTextFlags.Password);
            if(ImGui.Button("Join Game"))
            {
                try
                {
                    var guest=Invite.Parse(input.ToString());
                    input.Clear();
                    message="";
                    link=Link.Start(guest,null,log);
                }
                catch(FormatException){message="Paste the complete WM4 code.";}
            }
            if(message!="") ImGui.Text(message);
            ImGui.Separator();
            ImGui.Text("Watchmates 0.4.1 by celticarms | MIT");
            ImGui.Text("BRUTAL game development framework is");
            ImGui.Text("Copyright (c) 2024 Ahwoo Limited.");
        }
        finally {ImGui.End();}
    }
    static void Copy(string code)
    {
        ImGui.SetClipboardText(code);
        message="Invite copied.";
    }
}
