using Torpedia;
using TorpediaML;
using HarmonyLib;

namespace Watchmates;

public sealed partial class Mod : ITorpediaMod
{
    static Link? link;
    static object? vessel;
    static FileInfo? joinedFile;
    static void ClearDownloadedWorld(){
        try{
            if(joinedFile!=null){
                joinedFile.Delete();
                joinedFile.Directory?.Delete(false);
            }
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
            log($"Temporary world cleanup skipped ({ex.GetType().Name}).");
        }
        joinedFile=null;
    }
    static object? oldWorld;
    // Unlike the headless host, an interactive host keeps its own save slot.
    // Only export a temporary checkpoint when an authenticated guest requests it.
    static Func<bool>? exportFinished;
    static FileInfo? exportFile;
    static long exportStarted;
    static readonly List<TaskCompletionSource<byte[]>> joiningGuests=new();
    static void CloseExport()
    {
        foreach(var guest in joiningGuests)guest.TrySetCanceled();
        joiningGuests.Clear();
        exportFinished=null;
        if(exportFile is not {} file)return;
        exportFile=null;
        try{file.Delete();file.Directory?.Delete(false);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){
            log($"Host checkpoint cleanup skipped ({e.GetType().Name}).");
        }
    }
    static void ExportForGuests(Link host)
    {
        if(exportFinished==null){
            if(host.requests.IsEmpty || GameSave.InFlight)return;
            while(host.requests.TryDequeue(out var nextGuest))joiningGuests.Add(nextGuest);
            exportFile=new FileInfo(Path.Combine(Directory.CreateTempSubdirectory("WM-host-").FullName,"world.save"));
            var previous=GameSave.LastWritten;
            exportFinished=()=>GameSave.LastWritten!=previous;
            exportStarted=Environment.TickCount64;
            Torpedia.EulerianWaterSim.MoleManager.HoldThreads();
            try{
                new CompressedGameSave(exportFile).Save();
                GameSave.CompleteInFlight();
            }finally{Torpedia.EulerianWaterSim.MoleManager.ReleaseThreads();}
        }
        if(Environment.TickCount64-exportStarted>30000)throw new TimeoutException("Host checkpoint timed out.");
        if(GameSave.InFlight)return;
        exportFile?.Refresh();
        if(!exportFinished() || exportFile is null || exportFile.Length is <=0 or >33554432)
            throw new IOException("Host checkpoint unavailable.");
        var bytes=File.ReadAllBytes(exportFile.FullName);
        foreach(var guest in joiningGuests)guest.TrySetResult(bytes);
        CloseExport();
    }
    static JoinWindow joinWindow=new();
    static long next;
    static Action<string> log = _ => {};

    public void OnLoad(ModContext context)
    {
        log = message => context.Log(message);
        AppDomain.CurrentDomain.ProcessExit+=(_,_)=>ClearDownloadedWorld();
        WindowFocus.Configure(log);
        InstallHooks();
        StartDedicated();
    }
    static void InstallHooks()
    {
        new Harmony("watchmates.crew").Patch(
            AccessTools.Method(typeof(Torpedia.App.Game), "OnFrame", new[] { typeof(double) }),
            postfix: new HarmonyMethod(typeof(Mod), nameof(Frame)));
        new Harmony("watchmates.menu").Patch(AccessTools.Method(typeof(Torpedia.Ui.MainMenuUi),"Draw"),
            postfix:new HarmonyMethod(typeof(Mod),nameof(Menu)));
        new Harmony("watchmates.ping").Patch(AccessTools.Method(typeof(Torpedia.App.Game),"AuthorUi"),
            postfix:new HarmonyMethod(typeof(Mod),nameof(PingOverlay)));
        var stats=typeof(Human).Assembly.GetType("Torpedia.Ui.CrewStatsBlock",true)!;
        var crew=new Harmony("watchmates.activity");
        crew.Patch(AccessTools.Method(stats,"Activity"),postfix:new HarmonyMethod(typeof(Mod),nameof(ShowActivity)));
        crew.Patch(AccessTools.Method(stats,"CanCancel"),postfix:new HarmonyMethod(typeof(Mod),nameof(CanCancelReplica)));
        HookOrders();
    }

    // Never start or cancel a local AI task just to update a replica's labels.
    static void CanCancelReplica(Human __0,ref bool __result)
    {
        if(Replica && actorTasks.ContainsKey(__0.ReferenceId))__result=false;
    }
    static void ShowActivity(Human __0,ref ReadOnlySpan<char> __result)
    {
        if(Replica && actorTasks.TryGetValue(__0.ReferenceId,out var task))
            __result=ActivityLabel(__0,task).AsSpan();
    }
    static string ActivityLabel(Human worker,string task)
    {
        if(worker.State!=AgentState.Alive)return worker.State==AgentState.Sleep?"Sleeping":worker.State.ToString();
        if(GameManager.PlayerSubmarine is {HasHelmsman:true} sub && ReferenceEquals(sub.Helm?.Operator,worker))
            return "Operating Manual Helm";
        return task switch {
            ""=>"Idle", "HarvestTask"=>"Harvesting", "MoveToTask"=>"Moving", "EatTask"=>"Eating", "OperateTask"=>"Operating",
            "SleepInBedTask"=>"Going to bed", "CatchBreathTask"=>"Catching breath",
            _=>task.EndsWith("Task",StringComparison.Ordinal)?task[..^4]:task
        };
    }

    static readonly WorkType[] jobs = Enum.GetValues<WorkType>();
    static long sailorRoll;
    static SailorDraft RollSailor()
    {
        var persona=Persona.CreateNewPersona();
        var preview=new SailorPreview(++sailorRoll,persona.Name,
            persona.TraitsView.ToArray().Select(t=>t.Name).ToArray(),
            Enum.GetValues<Skill>().Select(s=>persona.SkillLevel(s)).ToArray());
        return new(preview,name=>{
            var ship=GameManager.PlayerSubmarine;
            if(ship is null || Objects().OfType<Human>().Count(h=>h.IsWorker && !h.IsDead)>=Link.MaxPlayers)return null;
            persona.UpdateName(name.Length==0?preview.Name:name);
            var sailor=ThingCreator.CreateStartingCrewMember(ship,persona);
            if(sailor is not {IsWorker:true,IsDead:false})return null;
            nextStock=0;
            Grid2 cell=sailor.LocalGridCoord;
            var saved=PersonaData.SerializePersonaData(sailor.Persona);
            var outfit=Objects().OfType<Item>().Where(i=>ReferenceEquals(i.StoredParent,sailor)).Select(CaptureItem).ToArray();
            return new(sailor.ReferenceId,cell.x,cell.y,System.Text.Json.JsonSerializer.Serialize(saved,missionJson),outfit);
        });
    }
    static void Frame()
    {
        if(link==null)return;
        try
        {
            if(link.Streaming && link.RefreshRequired){Recover(true);return;}
            // Smooth every rendered frame. Do not hold a waiting reply until the next polling tick.
            if(!dedicated && link.Streaming && !reloading && link.Download==null &&
               GameManager.GameState is (GameState.Running or GameState.Paused) &&
               vessel!=null && ReferenceEquals(vessel,GameManager.PlayerSubmarine)){
                AdvanceMotion();
                if(received>0 && link.TakePose() is {} pose)FollowPose(pose);
            }
            if(Environment.TickCount64<next && !(link.Streaming && link.HasIncoming))return;
            next=Environment.TickCount64+30;
            if(link.Download is byte[] bytes){
                if(!dedicated && !reloading && vessel==null && OperatingSystem.IsWindows()){
                    if(link.Error!=null){Stop(link.Error);return;}
                    var window=Torpedia.App.Game.Instance.Window.Context.Window;
                    var size=window.Size;
                    bool waiting=joinWindow.Waiting;
                    if(!joinWindow.Ready(Environment.TickCount64,window.IsFocused,size.X,size.Y)){
                        if(!waiting)log("Waiting for a stable foreground window before loading.");
                        return;
                    }
                }
                link.Download=null;
                reloading=false;
                ClearDownloadedWorld();
                var dir=Directory.CreateTempSubdirectory("WM-join-");
                var file=new FileInfo(Path.Combine(dir.FullName,"world.save"));
                joinedFile=file;
                File.WriteAllBytes(file.FullName,bytes);
                log("Loading server checkpoint.");
                XmlSaveLoad.LoadWorld(new CompressedGameSave(file),ImguiMode.Game);
                return;
            }
            if(reloading){if(link.Error!=null) Stop(link.Error);return;}
            if(oldWorld!=null && ReferenceEquals(oldWorld,GameManager.PlayerSubmarine))return;
            oldWorld=null;
            if (dedicated) {
                link.FlushLog();
                if (link.Error != null) { Stop(link.Error); return; }
                ReportServer();
            }
            if (GameManager.GameState == GameState.Saving || (!dedicated && MenuDiorama.IsActive)) return;
            if (GameManager.GameState is not (GameState.Running or GameState.Paused)
                || GameManager.PlayerSubmarine == null)
            {
                if (vessel != null && !(dedicated && GameManager.GameState == GameState.Event))
                    Stop("Left play. Host or join again.");
                return;
            }
            if (vessel != null && !ReferenceEquals(vessel, GameManager.PlayerSubmarine))
            { Stop("Submarine changed."); return; }
            var update=link.RosterUpdate;
            if(update!=null){
                applying=true;
                try{
                    if(update.Sailors is {} sailors){
                        foreach(var spawn in sailors)
                            if(!update.Crew.Any(c=>c.Id==spawn.Id) || !AddSailor(spawn)){
                                Recover(true);
                                return;
                            }
                    }
                    foreach(var row in update.Crew){
                        var person=Objects().OfType<Human>().FirstOrDefault(h=>h.ReferenceId==row.Id);
                        if(person is {IsWorker:false,IsDead:false} && Dock is {} port)
                            {
                            person.CleanStorage();
                            person.NonPlayableCharacter=false;
                            port.HireCrewMember(person);
                        }
                    }
                }finally{applying=false;}
            }
            var roster = new List<Human>();
            var pool = Agents.DensePool;
            foreach (var slot in pool.ActiveSlots)
                if (pool.AtSlot(slot) is Human h && !h.IsDead && h.IsWorker)
                    roster.Add(h);
            if (roster.Count == 0 && vessel == null) return;
            vessel = GameManager.PlayerSubmarine;
            if(!dedicated && link.Persistent){
                UpdateServerPause(link.Joining?0:1);
                ExportForGuests(link);
            }
            roster.Sort((a,b) => a.ReferenceId.CompareTo(b.ReferenceId));
            var shifts = Enumerable.Range(0,CrewSchedules.Count).Select(CrewSchedules.IdAt).ToArray();
            var layout = System.Text.Json.JsonSerializer.Serialize(new {
                protocol = 17,
                version = typeof(Human).Assembly.GetName().Version?.ToString(),
                jobs = jobs.Select(j => j.ToString()),
                schedules = shifts.Select(id => new {id, name = CrewSchedules.NameOf(id).ToString()}),
                people = roster.Select(h => new {id = h.ReferenceId, name = h.DisplayName})
            });
            int[] Capture() => roster.SelectMany(h => jobs.Select(j => h.Persona.WorkLevel(j))
                .Prepend(h.ScheduleId)).ToArray();
            if(update!=null && !link.AdoptRoster(layout)){Recover(true);return;}
            SendHelm();
            if(link.Streaming && link.LayoutChanged(layout)){Recover(true);return;}
            long previous=link.Character;
            link.Tick(layout, Capture, (index,value) => {
                var person = roster[index / (jobs.Length+1)];
                var field = index % (jobs.Length+1);
                if (field == 0)
                {
                    if (!shifts.Contains(value) || !CrewSchedules.Move(person,value))
                        log("Rejected schedule change.");
                }
                else
                {
                    if (value is < 0 or > 5) return;
                    person.Persona.SetWorkLevel(jobs[field-1],value);
                }
            }, order => Apply(order,roster), (int)GameManager.GameSpeed, value => {
                var speed=(GameSpeed)value;
                if(Enum.IsDefined(speed) && GameManager.GameSpeed!=speed)
                    GameManager.GameSpeed=speed;
            }, () => Snapshot(roster), (world,age) => { applying=true; try {Follow(world,age,roster);} finally {applying=false;} },
                roster.Select(h=>h.ReferenceId).ToArray(),()=>GameManager.PlayerSubmarine.Helm?.Operator?.ReferenceId??0,RollSailor);
            if(!dedicated && link.Streaming && received>0)WindowFocus.Joined();
            if(!dedicated && link.Streaming && previous!=link.Character && MyWorker is {} me){
                CursorManager.Instance.SelectedHuman=me;
                CameraController.FlyToVesselAndLock();
                log($"Assigned crew {me.ReferenceId} {me.DisplayName}");
            }
            if(needsRecovery || link.RefreshRequired){Recover(link.RefreshRequired);return;}
            if (dedicated){
                if(link.Persistent)ReturnOfflineCrew(roster);
                UpdateServerPause(link.Players);
            }
        }
        catch(Exception ex) { log(ex.ToString());Stop(ex.Message); }
    }

    static void Stop(string reason)
    {
        if (dedicated) {
            Report("Stopped. " + reason);
            resumeSpeed=null;
        }
        if(!dedicated && link?.Persistent==true)UpdateServerPause(1);
        CloseExport();
        ClearDownloadedWorld();
        joinWindow=new();
        selectedCrew=0; watching=false; customName=null; creating=false; oldWorld=null; lastRecovery=0; reloading=false; ResetWorld();
        link?.Close();
        remoteDirection=localDirection=sent=0;
        expires=0; delta=0; submittedBuilds.Clear(); rosterRefreshes.Clear();
        input?.Clear(); external?.Clear();
        link = null;
        vessel = null;
        message = reason=="Left room." ? "" : "Session ended. Check the log.";
        log("Stopped: " + reason);
    }
}
