using Simulation.Core;
using static Agents.Algorithmic.Flow;
using static Agents.Algorithmic.Business;

namespace Agents.Algorithmic;

internal sealed record MachineSample(long Tick,long Machine,long Cycles,Cell Position,long Stock,long Capacity);
internal sealed record TruckSample(long Tick,long Vehicle,long Route,long Cycles,long Volume);
internal sealed record Deployment(long Plant,string Model,string Item,Cell Position,long Tick);
internal sealed record ConstraintSample(long Plant,string Item,string Reason,long Samples,long Missing,long Full,
    long Stock,long Remote,long Capacity,long Produced,long Elapsed,long Cycles,long FillPercent,long Paid,long Target);

internal sealed partial class PortfolioMemory
{
    public List<MachineSample> Mines {get;init;}=[];
    public List<TruckSample> Fleet {get;init;}=[];
    public Deployment? PlannedMine {get;set;}
    public long SupplyAt {get;set;}
    public List<ConstraintSample> Limits {get;init;}=[];

    private bool SupplyValid()=>Mines is {Count:<=256} && Fleet is {Count:<=256} && Limits is {Count:<=128} &&
        Mines.All(x=>x is {Tick:>=0,Machine:>0,Cycles:>=0,Stock:>=0,Capacity:>=0} && x.Tick<=LastTick) &&
        Fleet.All(x=>x is {Tick:>=0,Vehicle:>0,Route:>0,Volume:>=0,Cycles:>=0} && x.Tick<=LastTick) &&
        Limits.All(x=>x is {Plant:>0,Item.Length:>0,Samples:>=0}) && SupplyAt>=0 &&
        (PlannedMine==null || PlannedMine is {Plant:>0,Model.Length:>0,Item.Length:>0,Tick:>=0});

    internal void RememberSite(Business b,Project p)
    {
        if(Stage is not ("E" or "F" or "G"))return;
        if(b.Memory.Proposals.FirstOrDefault(x=>x.Goal=="BuyMachine" && x.Plant==p.Plant && x.Model==p.Model)?.Site is {} site &&
           b.O.Resources.FirstOrDefault(r=>r.Position==site) is {} source)
            PlannedMine=new(p.Plant,p.Model,source.ItemId,site,b.Tick);
    }

    private void ObserveSupply(ControllerObservation o)
    {
        if(o.Tick%100!=0 || o.Retail==null)return;
        Mines.RemoveAll(x=>x.Tick<o.Tick-2000);
        Fleet.RemoveAll(x=>x.Tick<o.Tick-2000);
        foreach(var m in o.Equipment)
        {
            if(m.Deployed!=true)continue;
            var item=m.ResourceItem??o.EquipmentTypes.First(t=>t.Id==m.TypeId).ItemId;
            var store=o.Inventories.First(x=>x.Id==m.StorageId);
            BusinessMemory.Keep(Mines,new(o.Tick,m.Id.Value,m.CompletedCycles,m.Position,
                Free(store,item),store.Capacity/o.Map.Items.First(i=>i.Id==item).UnitVolume),256);
        }
        foreach(var r in o.Retail.Routes)
            BusinessMemory.Keep(Fleet,new(o.Tick,r.Vehicle,r.Id,r.Cycles,r.DeliveredVolume),256);
    }

    internal ConstraintSample Constraint(Business b,Line l,string item,long batch)
    {
        var o=b.O;
        var h=History.Find(x=>x.Id==l.Workshop.Id && x.Recipe==l.Recipe.Id);
        long samples=h?.Samples??0;
        var machines=o.Equipment.Where(x=>x.Deployed==true && x.ResourceItem==item).ToArray();
        long remote=0,capacity=0,produced=0,elapsed=0;
        foreach(var m in machines)
        {
            var storage=b.Store(m.StorageId);
            remote+=Free(storage,item);
            capacity+=storage.Capacity/b.Volume(item);
            var prior=Mines.FirstOrDefault(x=>x.Machine==m.Id.Value && x.Position==m.Position);
            if(prior==null) continue;
            var level=o.EquipmentTypes.First(t=>t.Id==m.TypeId).Levels.First(x=>x.Level==m.Level).ForResource(item);
            produced+=Math.Max(0,m.CompletedCycles-prior.Cycles)*level.CycleQuantity;
            elapsed=Math.Max(elapsed,b.Tick-prior.Tick);
        }
        long stock=Free(l.Input,item);
        var route=o.Retail!.Routes.FirstOrDefault(r=>r.Plan.Stops.Any(s=>s.Actions.Any(a=>!a.Load && a.Item==item && a.Inventory==l.Input.Id.Value)));
        long cycles=0,fill=0;
        if(route!=null && Fleet.FirstOrDefault(x=>x.Route==route.Id && x.Vehicle==route.Vehicle &&
            x.Cycles<=route.Cycles && x.Volume<=route.DeliveredVolume) is {} before &&
            o.Fleet?.Vehicles.FirstOrDefault(v=>v.Vehicle.Id==route.Vehicle) is {} truck)
        {
            cycles=route.Cycles-before.Cycles;
            if(cycles>0) fill=Math.Min(100,(route.DeliveredVolume-before.Volume)*100/(cycles*truck.Model.CapacityVolume));
        }
        long demand=Math.Max(0,Math.Max(l.Paid,l.Buyers)-l.Held);
        long target=batch*Math.Min(Ceil(demand,l.Recipe.OutputQuantity),Ceil(1000,Cycle(l)));
        bool shortInput=h is {Samples:>=10} && h.Starved*4>=h.Samples && stock<batch;
        bool elsewhere=o.Inventories.Any(i=>i.Id!=l.Input.Id && Free(i,item)>=batch);
        string reason=b.Cash<Investment.WorkingCapital(b) ? "WorkingReserve" :
            h is {Samples:>=10} && h.Full*4>=samples ? "OutputBlocked" :
            l.Buyers+l.Paid<=l.Held ? "WeakSales" :
            h is {Samples:>=10} && h.Staff*4>=samples ? "Labor" :
            shortInput && remote>0 && (machines.Any(m=>m.ReasonCode=="NoOutputSpace") || remote>=capacity) ? "MineFull" :
            shortInput && remote>=batch && route==null ? "MissingRoute" :
            shortInput && remote>=batch && cycles>=2 && fill>=85 ? "HaulCapacity" :
            shortInput && remote>=batch ? "SlowRoute" :
            shortInput && elsewhere ? "OtherStore" :
            shortInput && machines.Length>0 && elapsed>=300 && produced*1000<elapsed*target ? "ExtractionRate" :
            shortInput && !CanObtain(b,item) ? "WrongRecipe" :
            h is {Samples:>=10} && h.Running*5>=samples*4 ? "ProductionLimit" :
            Budget().PerPeriod(Budget().Travel)>800 ? "OwnerCapacity" : "Monitor";
        return new(l.Id,item,reason,samples,h?.Starved??0,h?.Full??0,stock,remote,capacity,produced,elapsed,cycles,fill,l.Paid,target);
    }

    internal void ReviewSupply(Business b)
    {
        if(b.O.Retail==null)return;
        bool reporting=b.Tick>=SupplyAt;
        if(reporting) SupplyAt=b.Tick+120;
        Limits.Clear();
        foreach(var l in b.Lines.DistinctBy(x=>x.Id))
        foreach(var i in l.Recipe.Ingredients)
        {
            var c=Constraint(b,l,i.ItemId,i.Quantity);
            BusinessMemory.Keep(Limits,c,128);
            if(c.Reason=="ExtractionRate" && Stage is "E" or "F" or "G") Extraction.Consider(b,l,c,i.Quantity);
            if(reporting) Report?.Invoke(new(b.Tick,b.Actor,"Bottleneck","measured",c.Reason,l.Id,i.ItemId,c,true));
        }
    }
}
