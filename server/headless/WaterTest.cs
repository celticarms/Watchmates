using Torpedia;
using Torpedia.EulerianWaterSim;

namespace Watchmates;

public sealed partial class Mod
{
    static void TestFlood()
    {
        var sub=GameManager.PlayerSubmarine;
        var sim=sub.MoleManager;
        var cells=(from x in Enumerable.Range(0,(int)sub.GridSize.X)
                   from y in Enumerable.Range(0,(int)sub.GridSize.Y)
                   let cell=new Grid2(x,y)
                   where sim.GetOpenMoleCount(cell)>0
                   select cell).ToArray();
        float Level()=>cells.Sum(g=>sim.GetWaterTotal(g,false));
        Console.WriteLine($"Grid {sub.GridSize} Rooms {sub.Rooms.Count} cells {cells.Length} active {sim.IsRunning} paused {sim.IsPaused} ticks {sim.Ticker} mode {sim.CurrentMode}");
        MoleManager.HoldThreads();
        try {
            var original=sim.SerializeWater();
            float initial=Level();
            foreach(var cell in cells.Where(g=>sim.GetOpenMoleCount(g)>0).OrderBy(g=>Math.Abs(g.x-17)+Math.Abs(g.y-10)).Take(4))
                sim.AddWaterGrid(cell,500);
            sim.CurrentMode=MoleManager.Mode.ReadyToCalculate;
            sim.ThreadedWork();
            sim.CurrentMode=MoleManager.Mode.ReadyToCalculate;
            sim.ThreadedWork();
            float wet=Level();
            var data=sim.SerializeWater();
            sim.RemoveAllWater();
            float dry=Level();
            sim.LoadWater(data);
            Console.WriteLine($"Flood initial {initial}, wet {wet}, cleared {dry}, restored {Level()}");
            if(wet<=0 || dry!=0 || Level()!=wet)throw new InvalidDataException("Flood round trip failed");
            Console.WriteLine("PASS water round trip");
            sim.RemoveAllWater();
            sim.LoadWater(original);
        } finally {MoleManager.ReleaseThreads();}
    }
}
