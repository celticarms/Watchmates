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
    static bool streamHost;
    static int profileSlot=1;
    static Torpedia.Human? MyWorker {
        get {
            if(link is not {Streaming:true,Character:>0})return null;
            var pool=Torpedia.Agents.DensePool;
            foreach(var slot in pool.ActiveSlots)
                if(pool.AtSlot(slot) is Torpedia.Human {IsWorker:true,IsDead:false} h && h.ReferenceId==link.Character)return h;
            return null;
        }
    }
    static bool Mine(Torpedia.Human? worker){
        if(worker is not null && worker.ReferenceId==link?.Character)return true;
        MoveNotice("Select your assigned crew member");
        return false;
    }
    static bool showDetails;
    static string DiveStatus(Torpedia.Human h,bool detailed=true)
    {
        var source=h.OxygenTank?.OxygenSource;
        if(source==null && !h.HeadUnderWater)return "";
        float ratio=Math.Clamp(source?.RemainingRatio??0,0,1);
        string gear=h.HasDivingEquipment?"Diving gear active":"Diving gear inactive";
        string air=source==null?"No tank":$"Tank {ratio:P0}";
        string warning=ratio<=0?"NO AIR":ratio<=.10f?"CRITICAL":ratio<=.25f?"LOW AIR":"";
        if(h.HeadUnderWater && !h.HasDivingAir)warning="NO DIVING AIR";
        if(!detailed && warning=="")return h.HeadUnderWater?air:"";
        string summary=detailed?gear+" | "+air:air;
        return summary+(warning==""?"":" | "+warning+(h.HeadUnderWater?" - surface now":" - refill before diving"));
    }

    static long selectedCrew;
    static bool watching,creating;
    static ImInputString? customName;
    static void DrawStats(string[] traits,int[] levels){
        ImGui.Text("Traits");
        if(traits.Length==0)ImGui.Text("None");
        foreach(var trait in traits)ImGui.Text("  "+trait);
        ImGui.Separator();
        var skills=Enum.GetValues<Torpedia.Skill>();
        for(int i=0;i<Math.Min(skills.Length,levels.Length);i++){
            if(i%2==1)ImGui.SameLine(220);
            ImGui.Text($"{skills[i]}   {levels[i]}");
        }
        ImGui.Separator();
    }
    static void PickCrew(Link guest)
    {
        if(guest.Character!=0 || (guest.Choices.Length==0 && !guest.CanCreate) || watching)return;
        ImGui.SetNextWindowPos(new float2(300,230),ImGuiCond.Once);
        bool visible=ImGui.Begin("Choose your crew member",ImGuiWindowFlags.AlwaysAutoResize);
        try{
            if(!visible)return;
            ImGui.Text("Choose an available sailor. Your profile keeps this character on reconnect.");
            var options=Objects().OfType<Torpedia.Human>()
                .Where(h=>guest.Choices.Contains(h.ReferenceId) && h.IsWorker && !h.IsDead).OrderBy(h=>h.ReferenceId).ToArray();
            if(guest.CanCreate){
                if(!creating && ImGui.Button("Create new sailor")){
                    creating=true;
                    if(guest.Preview==null)guest.Submit(new("roll-sailor"));
                }
                if(creating){
                    if(guest.Preview is {} preview){
                        ImGui.Text("Rolled name   "+preview.Name);
                        customName??=new ImInputString(128,"");
                        ImGui.InputText("Custom name (optional)",customName);
                        DrawStats(preview.Traits,preview.Skills);
                        if(ImGui.Button("Reroll traits and skills"))guest.Submit(new("roll-sailor"));
                        ImGui.SameLine();
                        if(ImGui.Button("Create and play")){
                            guest.Submit(new("create-sailor",Target:preview.Roll,Def:customName.ToString()));
                            MoveNotice("Request sent. Waiting for server.");
                        }
                        ImGui.Text("Reroll replaces the entire sailor. Your custom name stays.");
                        ImGui.Text("Your sailor joins the current crew immediately.");
                    }else ImGui.Text("Rolling a new sailor...");
                    if(guest.CreationError is {} reason)ImGui.Text(reason);
                    if(ImGui.Button("Back"))creating=false;
                    return;
                }
                ImGui.Separator();
            }
            if(options.Length==0){
                if(ImGui.Button("Spectate for now"))watching=true;
                return;
            }
            if(!options.Any(h=>h.ReferenceId==selectedCrew))selectedCrew=options[0].ReferenceId;
            for(int i=0;i<options.Length;i++){
                var h=options[i];
                if(i%3!=0)ImGui.SameLine();
                if(ImGui.Button(h.DisplayName+"###candidate"+h.ReferenceId))selectedCrew=h.ReferenceId;
            }
            var choice=options.First(h=>h.ReferenceId==selectedCrew);
            ImGui.Separator();
            ImGui.Text(choice.DisplayName);
            DrawStats(choice.Persona.TraitsView.ToArray().Select(t=>t.Name).ToArray(),
                Enum.GetValues<Torpedia.Skill>().Select(s=>choice.Persona.SkillLevel(s)).ToArray());
            if(ImGui.Button("Play as "+choice.DisplayName+"###claim")){
                guest.Submit(new("choose",choice.ReferenceId));
                MoveNotice("Character requested");
            }
            ImGui.SameLine();
            if(ImGui.Button("Spectate for now"))watching=true;
        }finally{ImGui.End();}
    }
    static void PingOverlay()
    {
        if(dedicated || vessel==null || link is not {Streaming:true,Host:false} guest)return;
        PickCrew(guest);
        ImGui.SetNextWindowPos(new float2(286,168),ImGuiCond.Once);
        var visible=ImGui.Begin("Watchmates server ping",ImGuiWindowFlags.AlwaysAutoResize |
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoFocusOnAppearing);
        try{
            hudDirection=0;
            if(!visible)return;
            var mine=MyWorker;
            if(mine is not null){
                if(ImGui.Button(mine.DisplayName+"###myCrew"))Torpedia.CursorManager.Instance.SelectedHuman=mine;
            }else if(guest.Choices.Length>0 || guest.CanCreate){
                if(ImGui.Button("Choose crew"))watching=false;
            }else ImGui.Text("Spectating");
            ImGui.SameLine();
            ImGui.Text(guest.PingMs is int ms ? $"{ms} ms" : "...");
            ImGui.SameLine();
            if(ImGui.Button(showDetails?"Less###details":"More###details"))showDetails=!showDetails;
            if(Torpedia.GameManager.PlayerSubmarine is {} sub){
                if(sub.HasHelmsman && sub.Helm?.Operator?.ReferenceId==guest.Character){
                    ImGui.Button("Hold left");
                    if(ImGui.IsItemActive())hudDirection=-1;
                    ImGui.SameLine();
                    ImGui.Button("Hold right");
                    if(ImGui.IsItemActive())hudDirection=1;
                    hudHeld=Environment.TickCount64;
                }
            }
            if(mine is not null && DiveStatus(mine,showDetails) is {Length:>0} status)ImGui.Text(status);
            if(moveUntil>Environment.TickCount64)ImGui.Text(moveNotice);
            if(!showDetails)return;
            ImGui.Text(guest.UdpActive ? $"Movement  UDP  {guest.MotionPing} ms" : "Movement  TCP");
            if(ImGui.Button(Torpedia.CameraController.IsLockedToVessel?"Free camera":"Follow ship")){
                if(Torpedia.CameraController.IsLockedToVessel)Torpedia.CameraController.ReleaseLock();
                else Torpedia.CameraController.FlyToVesselAndLock();
            }
            if(mine is not null && ImGui.Button("Stow All"))StowAllIntent();
            if(HelmStatus!="")ImGui.Text(HelmStatus);
            if(Torpedia.GameManager.PlayerSubmarine is {} ship)
                ImGui.Text($"Throttle {ship.Throttle:F1}   {ship.HorizontalSpeed:F2} m/s");
            if(Dock is {} p && DockVisible(p))
                ImGui.Text(p.BothClampsAttached?"Dock attached":p.PortClampsLocked?"Dock lowering":"Dock released");
            if(Torpedia.CursorManager.Instance.SelectedHuman is {IsWorker:true} worker){
                if(worker.State==Torpedia.AgentState.Sleep)ImGui.Text($"Sleeping   {worker.RestRatio:P0} rest");
                else if(actorTasks.TryGetValue(worker.ReferenceId,out var task))
                    ImGui.Text("Server task  "+ActivityLabel(worker,task));
                if(worker.IsAlive && worker.ReferenceId==guest.Character){
                    if(ImGui.Button("Go to bed")){guest.Submit(new("sleep",worker.ReferenceId));MoveNotice("Sleep order sent");}
                    if(Torpedia.GameManager.PlayerSubmarine?.Helm is {} station && !station.IsOperated){
                        ImGui.SameLine();
                        if(ImGui.Button("Operate helm"))RequestOperator(station,worker);
                    }
                }
            }
        }finally{ImGui.End();}
    }
    static void Menu()
    {
        WindowFocus.Place();
        ImGui.SetNextWindowPos(new float2(28,90),ImGuiCond.FirstUseEver);
        var show=ImGui.Begin("Watchmates | Direct IP",ImGuiWindowFlags.AlwaysAutoResize);
        try
        {
            if(!show)return;
            if(dedicated)
            {
                ImGui.Text("Dedicated server | Graphics enabled");
                if(link==null) ImGui.Text("Stopped. Restart the server launcher.");
                else {
                    ImGui.Text($"{link.Count} / 8 connected | {link.Address}:{serverPort}");
                    if(link.LanCode!="" && ImGui.Button("Copy private code")) Copy(link.LanCode);
                    ImGui.Text("Load a disposable matching save.");
                    if(ImGui.Button("Stop server")) Stop("Operator stopped the server.");
                }
                return;
            }
            if(starting!=null)
            {
                if(!starting.IsCompleted){ImGui.Text("Preparing private invite...");return;}
                if(starting.IsCompletedSuccessfully)
                {
                    var host=starting.Result;
                    link=Link.Start(host.Config,host.Gateway,log,persistent:streamHost);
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
                            ImGui.Text(link.Persistent?"Forward TCP and UDP 47381 to the address above.":"Forward TCP 47381 to the address above.");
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
                    ImGui.Text(link.Persistent?"Load your world. Invited guests receive a copy.":"Share privately. Load matching test saves.");
                    if(link.Persistent)ImGui.Text("UDP 47381 needs manual forwarding for Internet movement.");
                    }
                }
                else if(joinWindow.Waiting)ImGui.Text("Focus this window to load the server world.");
                else ImGui.Text(link.Connected?"Connected. Wait for server world or load the host's save.":"Connecting directly...");
                if(ImGui.Button("Leave Room")) Stop("Left room.");
                return;
            }
            ImGui.Checkbox("Stream host world (experimental)",ref streamHost);
            if(streamHost)ImGui.Text("Guests download your save. Keep the invite private.");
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
            if(ImGui.Button($"Local player {profileSlot}  >"))profileSlot=profileSlot%8+1;
            ImGui.SameLine();
            if(ImGui.Button("Join Game"))
            {
                try
                {
                    var guest=Invite.Parse(input.ToString()) with {Profile=PlayerKeys.PathFor(profileSlot)};
                    input.Clear();
                    message="";
                    link=Link.Start(guest,null,log);
                }
                catch(FormatException){message="Paste the complete WM4 code.";}
            }
            if(message!="") ImGui.Text(message);
            ImGui.Separator();
            ImGui.Text($"Watchmates {typeof(Mod).Assembly.GetName().Version!.ToString(3)} by celticarms | MIT");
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
