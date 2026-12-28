using Brutal.Numerics;
using HarmonyLib;
using Torpedia;
using Torpedia.Missions;
using System.Text.Json;

namespace Watchmates;

public sealed partial class Mod
{
    static bool applying;
    static readonly Action<Human,Bed> resumeBed=AccessTools.Method(typeof(Human),"ResumeInBed")
        .CreateDelegate<Action<Human,Bed>>();
    static bool Replica=>link is {Streaming:true,Host:false} && vessel!=null && !applying && !replay && !reloading;
    static readonly Dictionary<long,string> actorTasks=[];
    static readonly JsonSerializerOptions missionJson=new(){IncludeFields=true};
    record Journal(List<MissionSave> Missions,MissionBookSave Book);
    static string? lastMissions;
    static string JournalState()=>JsonSerializer.Serialize(new Journal(MissionLog.Write()??[],MissionLog.WriteBook()),missionJson);

    static Dictionary<long,Agent> LiveActors()
    {
        var pool=Agents.DensePool;
        var index=new Dictionary<long,Agent>();
        foreach(var slot in pool.ActiveSlots)
            if(pool.AtSlot(slot) is {ReferenceId:>0,IsDestroying:false} a)index[a.ReferenceId]=a;
        return index;
    }

    static Actor[] CaptureActors()=>LiveActors().Values.Select(a=>new Actor(a.ReferenceId,a.WorldPosition.X,a.WorldPosition.Y,
            a.CurrentHealth,!a.IsDead,a.Task?.GetType().Name??"",a.FacingRight,(int)a.State)).ToArray();

    static void ApplyActors(Actor[] agents,bool positions=true)
    {
        var index=LiveActors();
        actorTasks.Clear();
        foreach(var a in agents){
            if(index.GetValueOrDefault(a.Id) is not Agent actor)continue;
            actorTasks[a.Id]=a.Task;
            // Torpedia's IsAlive checks the exact active state. Sleep, Medical
            // and Frozen still belong to the roster and can recover in place.
            if(!a.Alive){if(!actor.IsDead)actor.Kill();continue;}
            if(actor.IsDead){needsRecovery=true;continue;}
            if(a.State is int value){
                var state=(AgentState)value;
                if((int)state!=value || !Enum.IsDefined(state) || state==AgentState.Dead)
                    throw new InvalidDataException("Invalid living actor state.");
                if(actor.State!=state)actor.State=state;
            }
            if(a.Health>0 && a.Health<=actor.MaximumHealth)setHealth(actor,a.Health);
            if(positions && actor is not Human {IsWorker:true})MoveAgent(actor,a.X,a.Y);
            actor.PreferFacingRight=a.Right;
            actor.ApplyFacing();
        }
    }

    static Simulation CaptureSimulation(List<Thing> all)
    {
        var parts=all.OfType<Structure>().Where(t=>t is not Blueprint && ReferenceEquals(t.Parent,GameManager.PlayerSubmarine))
            .Select(t=>{
                Grid2 p=t.LocalGridCoord;
                var tr=t.Transform;
                return new Part(t.ReferenceId,t.StructureDef.Id,p.x,p.y,tr.LocalRotation,tr.LocalScale.X,tr.LocalScale.Y);
            }).ToArray();
        // The grid membership test uses the transform, including for the port winch attachments.
        var poses=all.OfType<Item>().Select(i=>new ItemPose(i.ReferenceId,i.Transform.Position.X,i.Transform.Position.Y)).ToArray();
        var benches=all.OfType<ManufacturingDevice>().Where(m=>ReferenceEquals(m.Parent,GameManager.PlayerSubmarine))
            .Select(m=>new BenchState(m.ReferenceId,m.AvailableManufacturingTasks.Select(t=>
                new CraftRow(t.TaskId,t.TaskItemIndex,t.Count,(int)t.Mode,t.IsActive,t.StartCount,t.OutOfResources)).ToArray(),
                m.CurrentProgress,m.CurrentManufacturingTask?.TaskId)).ToArray();
        var origin=GameManager.PlayerSubmarine!.WorldPosition;
        return new(parts,JournalState(),poses,benches,origin.X,origin.Y);
    }

    static void Assign(Thing t,long id){
        if(t.ReferenceId==id)return;
        t.ReferenceId=id;
        Thing.ClaimReferenceId(id);
    }
    static void ApplySimulation(Simulation sim,WorldState world,Submarine ship)
    {
        var index=Objects().ToDictionary(t=>t.ReferenceId);
        var builds=world.Builds!;
        var parts=sim.Parts.Select(s=>s.Id).ToHashSet();
        foreach(var b in ship.Blueprints.ToArray())
            if(!b.IsDestroying && !builds.Any(x=>x.Id==b.ReferenceId)) b.OnDestroy();
        foreach(var s in index.Values.OfType<Structure>())
            if(s is not Blueprint && ReferenceEquals(s.Parent,ship) && !parts.Contains(s.ReferenceId) && !s.IsDestroying)
                s.HandleDestroyed();
        foreach(var p in sim.Parts){
            if(index.ContainsKey(p.Id) || builds.Any(b=>b.Id==p.Id))continue;
            Grid2 cell=new(p.X,p.Y);
            if(!ship.IsOutOfBounds(cell) && Torpedia.App.GameBoot.Defs.TryFind<ThingDef>(p.Def,out var def) &&
               def is StructureDef d && ThingCreator.Create(ship,cell,d,p.Angle,new float2(p.Sx,p.Sy)) is {} structure)
                Assign(structure,p.Id);
        }
        foreach(var p in builds){
            if(index.ContainsKey(p.Id))continue;
            Grid2 cell=new(p.X,p.Y);
            if(!ship.IsOutOfBounds(cell) && Torpedia.App.GameBoot.Defs.TryFind<ThingDef>(p.Def,out var def) &&
               def is StructureDef d && ThingCreator.Build(ship,cell,d,p.Angle,new float2(p.Sx,p.Sy)) is {} b)
                Assign(b,p.Id);
        }
        if(sim.Benches!=null)foreach(var b in sim.Benches)
            if(index.GetValueOrDefault(b.Id) is ManufacturingDevice m && !m.IsDestroying)FollowBench(m,b);
        if(lastMissions!=sim.Missions || JournalState()!=sim.Missions){
            var saved=JsonSerializer.Deserialize<Journal>(sim.Missions,missionJson)??throw new InvalidDataException();
            if(JournalState()!=sim.Missions){
                MissionLog.Hold(saved.Missions,saved.Book);
                MissionLog.Resume();
            }
            lastMissions=sim.Missions;
        }
    }

    static StockState CaptureItem(Item item)
    {
        var parent=item.StoredParent;
        var pos=item.WorldPosition;
        return new(item.ReferenceId,item.ItemDef.Id,item.Quantity,parent?.ReferenceId??0,
            pos.X,pos.Y,(item as Equipment)?.OxygenSource?.OxygenTankTimeout,
            parent is Human holder && ReferenceEquals(holder.CarriedItem,item));
    }

    static void ApplyQuantity(Item item,StockState row)
    {
        if(!item.IsDestroying && item.ItemDef.Id==row.Def && row.Count>0 &&
           (item.StoredParent?.ReferenceId??0)==row.Container && item.Quantity!=row.Count)
            item.Quantity=row.Count;
    }

    static void ApplyInventory(Submarine ship,Authority state,StockState[] rows,float x,float y)
    {
        var present=state.Loose.ToHashSet();
        var index=Objects().ToDictionary(t=>t.ReferenceId);
        foreach(long id in previousLoose){
            if(present.Contains(id) || index.GetValueOrDefault(id) is not Item item)continue;
            // Loose is the server's complete item set. A local drift across a
            // grid boundary must not protect a deleted replica from removal.
            if(item.StoredParent is not null)item.DropFromParentStorage();
            item.OnDestroy();
            index.Remove(id);
        }
        foreach(var row in rows){
            if(row.Count<=0 || row.Id<=0 || index.ContainsKey(row.Id) ||
               !float.IsFinite(row.X) || !float.IsFinite(row.Y) ||
               Math.Abs(row.X-x)>200 || Math.Abs(row.Y-y)>200 ||
               !Torpedia.App.GameBoot.Defs.TryFind<ThingDef>(row.Def,out var def) || def is not ItemDef kind)continue;
            var created=ThingCreator.Create(ship,new WorldPosition(row.X,row.Y),kind);
            if(created is null)continue;
            Assign(created,row.Id);
            created.Quantity=row.Count;
            index.Add(row.Id,created);
        }

        // Placement can merge or split stacks. Apply final counts after all transfers.
        ApplyContainers(index,rows);
        ApplyItemPoses(ship,index,rows,state.Sim);
        foreach(var row in rows){
            if(index.GetValueOrDefault(row.Id) is not Item item || item.IsDestroying || item.DefId!=row.Def)continue;
            ApplyQuantity(item,row);
            if(row.TankUsed is float used && float.IsFinite(used) && used>=0 &&
               item is Equipment {OxygenSource:{} source})
                source.OxygenTankTimeout=Math.Min(used,source.OxygenTankDepletionTime);
        }
        previousLoose=present;
    }

    static void ApplyContainers(Dictionary<long,Thing> index,StockState[] stock)
    {
        var redraw=new HashSet<Human>();
        foreach(var s in stock)
            if(index.GetValueOrDefault(s.Id) is Item item && item.DefId==s.Def &&
               item.StoredParent is {} old && (old.ReferenceId!=s.Container ||
                old is Human owner && ReferenceEquals(owner.CarriedItem,item)!=s.InHand)){
                if(old is Human h && item is Equipment)redraw.Add(h);
                item.DropFromParentStorage();
            }
        foreach(var s in stock)
            if(s.Container>0 && index.GetValueOrDefault(s.Id) is Item item && item.DefId==s.Def &&
               item.StoredParent is null && index.GetValueOrDefault(s.Container) is {} holder && !ReferenceEquals(item,holder))
            {
                // Hand cargo is visible and must not merge into a matching stack in a slot.
                if(s.InHand && holder is Human carrier){
                    if(carrier.CarriedItem is null)carrier.PutInHand(item);
                    continue;
                }
                if(holder.SetInStorage(item) && holder is Human h && item is Equipment)redraw.Add(h);
            }
        foreach(var h in redraw)h.RefreshLook();
    }

    static readonly Action<PhysicsThing> placeBody=AccessTools.Method(typeof(PhysicsThing),"PlaceBody")
        .CreateDelegate<Action<PhysicsThing>>();

    // Rebase from an absolute ship-local sample every frame. Accumulating
    // deltas here would double-move items already carried by the native grid.
    readonly record struct DeckMotion(Item Item,float X,float Y,float TargetX,float TargetY,long Start);
    static readonly Dictionary<long,DeckMotion> deckMotion=[];
    static void FollowDeck(Submarine ship)
    {
        var pos=ship.WorldPosition;
        long now=MotionTime();
        foreach(var m in deckMotion.Values){
            if(m.Item.IsDestroying || m.Item.StoredParent is not null)continue;
            float t=Math.Clamp((float)System.Diagnostics.Stopwatch.GetElapsedTime(m.Start,now).TotalMilliseconds/100f,0,1);
            PlaceLoose(m.Item,pos.X+m.X+(m.TargetX-m.X)*t,pos.Y+m.Y+(m.TargetY-m.Y)*t);
        }
    }

    static void PlaceLoose(Item item,float x,float y)
    {
        var old=item.Transform.Position;
        if(Math.Abs(old.X-x)<.0001f && Math.Abs(old.Y-y)<.0001f)return;
        item.SetAndCacheWorldPosition(new float2(x,y));
        placeBody(item);
    }

    static void ApplyItemPoses(Submarine ship,Dictionary<long,Thing> index,StockState[] stock,Simulation? sim)
    {
        var prior=deckMotion.Keys.ToHashSet();
        deckMotion.Clear();
        if(sim?.Poses is not {} poses)return;
        // The inventory can be older than the movement frame carrying it.
        // Carry deck items with the rendered ship, leaving world drops absolute.
        var deck=new HashSet<long>();
        foreach(var row in stock)if(row.Container==0)deck.Add(row.Id);
        var origin=ship.WorldPosition;
        float dx=origin.X-(sim.CargoOriginX??origin.X),dy=origin.Y-(sim.CargoOriginY??origin.Y);
        foreach(var p in poses){
            if(index.GetValueOrDefault(p.Id) is not Item t || t.IsDestroying || t.StoredParent is not null)continue;
            bool riding=deck.Contains(p.Id);
            float x=p.X+(riding?dx:0),y=p.Y+(riding?dy:0);
            if(!float.IsFinite(x)||!float.IsFinite(y))continue;
            if(riding){
                var local=t.Transform.Position;
                bool blend=prior.Contains(p.Id) && GameManager.GameSpeed!=GameSpeed.Paused &&
                    Math.Abs(local.X-x)<.5f && Math.Abs(local.Y-y)<.5f;
                deckMotion[p.Id]=new(t,(blend?local.X:x)-origin.X,(blend?local.Y:y)-origin.Y,
                    x-origin.X,y-origin.Y,MotionTime());
                if(blend)continue;
            }
            PlaceLoose(t,x,y);
        }
    }

    static readonly AccessTools.FieldRef<ManufacturingDevice,float> craftProgress=
        AccessTools.FieldRefAccess<ManufacturingDevice,float>("<CurrentProgress>k__BackingField");
    static void FollowBench(ManufacturingDevice m,BenchState b)
    {
        var tasks=m.AvailableManufacturingTasks;
        if(!float.IsFinite(b.Progress) || b.Rows.Any(r=>(uint)r.Recipe>=m.Recipes.Length ||
            !Enum.IsDefined((ManufacturingMode)r.Mode)) || b.Rows.Select(r=>r.Id).Distinct().Count()!=b.Rows.Length)
            throw new InvalidDataException("Invalid manufacturing queue");
        foreach(var t in tasks.ToArray())
            if(!b.Rows.Any(r=>r.Id==t.TaskId))m.RemoveTask(t.TaskId);
        for(int i=0;i<b.Rows.Length;i++){
            var r=b.Rows[i];
            var t=tasks.Find(t=>t.TaskId==r.Id);
            if(t==null){
                if(!m.AddTask().Done)throw new InvalidDataException("Unable to mirror manufacturing task");
                t=tasks[0];
                t.TaskId=r.Id;
            }
            if(!ReferenceEquals(tasks[i],t)){tasks.Remove(t);tasks.Insert(i,t);}
            if(t.TaskItemIndex!=r.Recipe)m.SetRecipe(t.TaskId,r.Recipe);
            t.Mode=(ManufacturingMode)r.Mode;
            t.IsActive=r.Active;
            t.Count=r.Count;
            t.StartCount=r.Start;
            t.OutOfResources=r.Missing;
        }
        m.CurrentManufacturingTask=tasks.Find(t=>t.TaskId==b.Current)!;
        craftProgress(m)=b.Progress;
    }

    static bool CraftIntent(ManufacturingDevice __instance,System.Reflection.MethodBase __originalMethod,
        object[] __args,ref CraftActionResult __result)
    {
        if(!Replica)return true;
        if(ReferenceEquals(__instance.Parent,vessel)){
            int id=__args.Length>0?(int)__args[0]:0;
            int value=__args.Length>1?Convert.ToInt32(__args[1]):0;
            link!.Submit(new("craft",X:id,Y:value,Def:__originalMethod.Name,Target:__instance.ReferenceId));
            __result=CraftActionResult.Ok;
        }
        return false;
    }
    static void Craft(Order o,Submarine ship)
    {
        if(Objects().FirstOrDefault(t=>t.ReferenceId==o.Target) is not ManufacturingDevice m ||
            !ReferenceEquals(m.Parent,ship) || m.IsDestroying)return;
        int id=o.X,v=o.Y;
        if(o.Def!="AddTask" && !m.AvailableManufacturingTasks.Any(t=>t.TaskId==id))return;
        CraftActionResult result;
        switch(o.Def){
            case "AddTask" when m.TaskCount<64:result=m.AddTask();break;
            case "RemoveTask":result=m.RemoveTask(id);break;
            case "SetRecipe" when (uint)v<m.Recipes.Length:result=m.SetRecipe(id,v);break;
            case "SetCount" when v is >=1 and <=9999:result=m.SetCount(id,v);break;
            case "SetActive" when v is 0 or 1:result=m.SetActive(id,v==1);break;
            case "SetMode" when v is >=0 and <256 && Enum.IsDefined((ManufacturingMode)v):result=m.SetMode(id,(ManufacturingMode)v);break;
            case "MoveTask" when v is -1 or 1:result=m.MoveTask(id,v);break;
            default:return;
        }
        log($"Bench {m.ReferenceId} {o.Def} task {id} value {v} accepted {result.Done}");
    }

    static void HookAuthority(Harmony h)
    {
        void Before(Type t,string method,string hook,Type[]? args=null)=>
            h.Patch(AccessTools.Method(t,method,args),prefix:new HarmonyMethod(typeof(Mod),hook));
        Before(typeof(Torpedia.App.Game),"StepWorld",nameof(AllowStep));
        Before(typeof(Agent),"Kill",nameof(AllowStep));
        foreach(var name in new[]{"AddTask","RemoveTask","SetRecipe","SetCount","SetActive","SetMode","MoveTask"})
            Before(typeof(ManufacturingDevice),name,nameof(CraftIntent));
        Before(typeof(Blueprint),"BlueprintComplete",nameof(AllowStep));
        Before(typeof(Blueprint),"DoWork",nameof(AllowStep));
        Before(typeof(MissionBoard),"Accept",nameof(AcceptIntent));
        Before(typeof(MissionBoard),"Abandon",nameof(AbandonIntent));
        Before(typeof(MissionBoard),"HandIn",nameof(HandIntent));
        Before(typeof(Item),"DropFromParentStorage",nameof(DropIntent));
        foreach(var method in AccessTools.GetTypesFromAssembly(typeof(Thing).Assembly).Where(t=>typeof(Thing).IsAssignableFrom(t) && !t.ContainsGenericParameters)
            .Select(t=>AccessTools.DeclaredMethod(t,"SetInStorage",[typeof(Item)])).Where(m=>m!=null && !m.IsAbstract && m.ReturnType==typeof(bool)))
            h.Patch(method,prefix:new HarmonyMethod(typeof(Mod),nameof(StoreIntent)));
        foreach(var m in typeof(ThingCreator).GetMethods().Where(m=>m.Name=="Build" && m.ReturnType==typeof(Blueprint)))
            h.Patch(m,prefix:new HarmonyMethod(typeof(Mod),m.GetParameters().Length==5?nameof(BuildIntent):nameof(TransformIntent)));
    }
    static bool AllowStep()=>!Replica;
    static bool AcceptIntent()=>Intent(new("accept"));
    static bool MissionIntent(string kind,int slot,int choice=0)=>!Replica ||
        (slot>=0 && slot<MissionLog.Count && Intent(new(kind,MissionLog.At(slot).Id,Mode:choice)));
    static bool HandIntent(int __0,int __1)=>MissionIntent("hand",__0,__1);
    static bool AbandonIntent(int __0)=>MissionIntent("abandon",__0);
    static bool Intent(Order order){
        if(!Replica)return true;
        link!.Submit(order);
        return false;
    }
    static bool StoreIntent(Thing __instance,Item __0)=>!Replica || (__0 is not null &&
        Intent(new("transfer",__0.ReferenceId,Target:__instance.ReferenceId,Source:__0.StoredParent?.ReferenceId??0)));
    static bool DropIntent(Item __instance)=>!Replica || Intent(new("transfer",__instance.ReferenceId,Source:__instance.StoredParent?.ReferenceId??0));
    static bool TransformIntent(GridBase __0,LocalGridCoord __1,StructureDef __2,Torpedia.Compat.Transform __3)=>
        !Replica || BuildIntent(__0,__1,__2,__3.LocalRotation,__3.LocalScale);
    static bool BuildIntent(GridBase __0,LocalGridCoord __1,StructureDef __2,float __3,float2 __4){
        if(!Replica)return true;
        Grid2 p=__1;
        return ReferenceEquals(__0,vessel) && Intent(new("build",0,p.x,p.y,(__4.X<0?1:0)|(__4.Y<0?2:0),__2.Id,__3));
    }
    static bool ApplyIntent(Order o,Submarine sub)
    {
        if(o.Kind=="craft"){Craft(o,sub);return true;}
        if(o.Kind=="accept"){
            if(GameManager.CurrentPort?.PortModel is {} port)MissionBoard.Accept(port);
            return true;
        }
        if(o.Kind is "hand" or "abandon"){
            if(o.Person is >0 and <=int.MaxValue && MissionLog.IndexOf((int)o.Person) is int slot && slot>=0 && slot<MissionLog.Count){
                if(o.Kind=="abandon")MissionBoard.Abandon(slot);
                else if(o.Mode is >=0 and <8)MissionBoard.HandIn(slot,o.Mode);
            }
            return true;
        }
        if(o.Kind!="transfer")return false;
        if(!Cargo(sub).TryGetValue(o.Person,out var item) || (item.StoredParent?.ReferenceId??0)!=o.Source ||
           o.Source==o.Target || item.StoredParent is not (null or Human or Storage))return true;
        var old=item.StoredParent;
        var dest=Objects().FirstOrDefault(t=>t.ReferenceId==o.Target);
        if(o.Target!=0 && !(dest is Human {IsAlive:true,IsWorker:true,OnPlayerVessel:true} human && human.CanCarryItem(item)
            || dest is Storage storage && ReferenceEquals(storage.Parent,sub) && storage.CheckStorageTypeFlags(item)))return true;
        if(old is not null)item.DropFromParentStorage();
        if(dest is not null && !dest.SetInStorage(item) && old is not null)old.SetInStorage(item);
        return true;
    }
}
