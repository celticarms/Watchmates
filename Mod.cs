using Torpedia;
using TorpediaML;
using HarmonyLib;

namespace Watchmates;

public sealed partial class Mod : ITorpediaMod
{
    static Link? link;
    static object? vessel;
    static long next;
    static Action<string> log = _ => {};

    public void OnLoad(ModContext context)
    {
        log = message => context.Log(message);
        InstallHooks();
    }
    static void InstallHooks()
    {
        new Harmony("watchmates.crew").Patch(
            AccessTools.Method(typeof(Torpedia.App.Game), "OnFrame", new[] { typeof(double) }),
            postfix: new HarmonyMethod(typeof(Mod), nameof(Frame)));
        new Harmony("watchmates.menu").Patch(AccessTools.Method(typeof(Torpedia.Ui.MainMenuUi),"Draw"),
            postfix:new HarmonyMethod(typeof(Mod),nameof(Menu)));
        HookOrders();
    }

    static readonly WorkType[] jobs = Enum.GetValues<WorkType>();
    static void Frame()
    {
        if (link == null || Environment.TickCount64 < next) return;
        next = Environment.TickCount64 + 50;
        try
        {
            if (GameManager.GameState == GameState.Saving) return;
            if (GameManager.GameState is not (GameState.Running or GameState.Paused)
                || GameManager.PlayerSubmarine == null)
            {
                if (vessel != null) Stop("Left play. Host or join again.");
                return;
            }
            if (vessel != null && !ReferenceEquals(vessel, GameManager.PlayerSubmarine))
            { Stop("Submarine changed."); return; }
            var roster = new List<Human>();
            var pool = Agents.DensePool;
            foreach (var slot in pool.ActiveSlots)
                if (pool.AtSlot(slot) is Human h && h.IsAlive && h.IsTripCrew && h.IsWorker)
                    roster.Add(h);
            if (roster.Count == 0 && vessel == null) return;
            vessel = GameManager.PlayerSubmarine;
            roster.Sort((a,b) => a.ReferenceId.CompareTo(b.ReferenceId));
            var shifts = Enumerable.Range(0,CrewSchedules.Count).Select(CrewSchedules.IdAt).ToArray();
            var layout = System.Text.Json.JsonSerializer.Serialize(new {
                version = typeof(Human).Assembly.GetName().Version?.ToString(),
                jobs = jobs.Select(j => j.ToString()),
                schedules = shifts.Select(id => new {id, name = CrewSchedules.NameOf(id).ToString()}),
                people = roster.Select(h => new {id = h.ReferenceId, name = h.DisplayName})
            });
            int[] Capture() => roster.SelectMany(h => jobs.Select(j => h.Persona.WorkLevel(j))
                .Prepend(h.ScheduleId)).ToArray();
            SendHelm();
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
            }, order => Apply(order,roster));
        }
        catch(Exception ex) { Stop(ex.Message); }
    }

    static void Stop(string reason)
    {
        link?.Close();
        remoteDirection=localDirection=sent=0;
        expires=0; delta=0; last=null;
        input?.Clear(); external?.Clear();
        link = null;
        vessel = null;
        message = reason=="Left room." ? "" : "Session ended. Check the log.";
        log("Stopped: " + reason);
    }
}





