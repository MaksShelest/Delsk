using System.Collections.Immutable;

namespace Simulation.Core;

public sealed record ConditionView(long Id,string Kind,long Inventory,int Condition,int Efficiency,long Warning,
    ImmutableArray<PartView> Parts,long Distance,long Work)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<WearRequirement> WearInputs { get; init; }
}
public sealed record WearRequirement(long Workshop,string Recipe,MaterialCost Required);
public sealed record PartView(string Item,long Stock,long Used,long Due,long Ticks);
internal sealed record ServiceRecord(long Id,string Kind,long Bay)
{
    public long[] Meter {get;init;}=new long[4];
    public long[] Used {get;init;}=new long[4];
    public long[] Packed {get;init;}=new long[11];
    public long Damage {get;set;}
    public long Warning {get;set;}
    public long Repair {get;set;}
    public long Distance {get;set;}
    public long Travel {get;set;}
    public long Work {get;set;}
    public int Points {get;set;}
    public int Duty {get;set;}
    public long Boxes {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long WearRemainder {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int Load {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SortedDictionary<string,int>? Scrap {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Warned {get;set;}
    internal ServiceRecord Copy()=>this with {Meter=[..Meter],Used=[..Used],Packed=[..Packed],Scrap=Scrap==null?null:new(Scrap,StringComparer.Ordinal)};
}

public sealed partial class SimulationEngine
{
    private readonly Dictionary<(bool Mobile,long Id),ServiceRecord> _service=[];
    private readonly Dictionary<long,ServiceRecord> _bays=[];
    private static readonly string[] Parts=["plank","steel","lubricant","spare"];
    private static readonly string[] PackItems=["bread","cheese","curd","cream","pastry","glass","spare","chip","board","controller","electronics"];
    private const long Scale=10000000;
    private void RegisterBay(BuildingState b)
    {
        if(_town==null||b.Type.Kind==BuildingKind.Warehouse)return;
        long bay=_nextId++;
        bool shop=b.Type.Kind==BuildingKind.Shop;
        var tx=_economy.Begin(Tick);
        tx.CreateInventory(bay,b.Owner,b.Position,shop?200:SupplyProfile?.BayCapacity??48);
        tx.Commit();
        ServiceRecord row=new(b.Id,shop?"shop":"plant",bay);
        _service.Add((false,b.Id),row);
        _bays.Add(bay,row);
    }
    private ServiceRecord MobileService(long id)
    {
        if(!_service.TryGetValue((true,id),out var m))
            _service.Add((true,id),m=new(id,_equipment.ContainsKey(id)?"machine":"vehicle",0));
        return m;
    }
    // Одинаковая очерёдность списания из общего запаса нужна и в живом мире,
    // и после загрузки. Состав меняется только при добавлении и восстановлении.
    private ServiceRecord[] _orderedService=[];
    private ServiceRecord[] ServiceOrder()
    {
        if (_orderedService.Length!=_service.Count)
            _orderedService=[.._service.Values.OrderBy(x=>x.Kind,StringComparer.Ordinal).ThenBy(x=>x.Id)];
        return _orderedService;
    }
    private ServiceRecord[] SaveService()=>[..ServiceOrder().Select(x=>x.Copy())];
    private void RestoreService(ServiceRecord[] saved)
    {
        _service.Clear();_bays.Clear();_orderedService=[];
        foreach(var state in saved)
        {
            var r=state.Copy();
            if(r.Damage is <0 or >Scale||r.Meter.Length!=4||r.Meter.Any(x=>x<0)||r.Used.Length!=4||
               r.Used.Any(x=>x<0)||r.Packed.Length!=PackItems.Length||r.Packed.Any(x=>x<0)||r.Repair<0||r.Warning<0||r.Points!=0)
                throw new CheckpointException("InvalidMaintenanceMeter");
            if (r.Kind=="plant" && SupplyProfile!=null)
            {
                if(r.WearRemainder<0 || r.WearRemainder>=200L*EconomyRules.Industry!.WearTicks ||
                    r.Load<0 || r.Repair>=EconomyRules.Industry!.RepairTicks ||
                    r.Scrap?.Any(x=>!_items.ContainsKey(x.Key) || x.Value is <=0 or >=100)==true)
                    throw new CheckpointException("InvalidPlantWear");
                if(r.Scrap!=null)r.Scrap=new(r.Scrap,StringComparer.Ordinal);
            }
            else if(r.WearRemainder!=0||r.Load!=0||r.Warned||r.Scrap!=null)throw new CheckpointException("UnexpectedPlantWear");
            if(r.Bay!=0)
            {
                var b=_buildings[r.Id];var inv=_economy.Inventories[r.Bay];
                if(inv.Owner!=b.Owner||inv.Position!=b.Position||inv.Id==b.Input||inv.Id==b.Output||
                    r.Kind!=(b.Type.Kind==BuildingKind.Shop?"shop":"plant")||inv.Capacity!=(r.Kind=="shop"?200:SupplyProfile?.BayCapacity??48))
                    throw new CheckpointException("InvalidMaintenanceBay");
                _bays.Add(r.Bay,r);
            }
            else if(r.Kind=="machine"?!_equipment.ContainsKey(r.Id):r.Kind!="vehicle"||!_vehicles.ContainsKey(r.Id))
                throw new CheckpointException("InvalidVehicleService");
            _service.Add((r.Bay==0,r.Id),r);
        }
        if(_buildings.Values.Any(b=>b.Type.Kind!=BuildingKind.Warehouse&&!Demolished(b.Id)&&!_service.ContainsKey((false,b.Id))))
            throw new CheckpointException("MissingMaintenanceBay");
    }
    private bool BayAccepts(ServiceRecord r,string item)=>r.Kind=="plant"?item=="box"||Parts.Contains(item):
        _buildings[r.Id].Type.Levels.Skip(1).SelectMany(l=>l.Materials).Any(m=>m.ItemId==item);
    private int EfficiencyOf(ServiceRecord r)=>SupplyProfile!=null && r.Kind=="plant"
        ? SupplyRules.Efficiency((int)(r.Damage/1000)) : r.Damage switch
    {
        <=1000000=>100,<=2500000=>97,<=5000000=>90,<=7500000=>80,_=>65
    };
    public static int ServiceUnits(int index,int level)=>Math.Max(0,level-index);
    private long Denominator(ServiceRecord r,IndustrialRules p)=>r.Kind switch
    {
        "plant"=>SupplyProfile is {} rules?rules.ServiceDenominator():Scale,"vehicle"=>800L*p.TruckDistance*100,_=>p.MachineTicks*100L
    };
    public ConditionView[] Conditions(ParticipantId actor)
    {
        if(EconomyRules.Industry is not {} p)return [];
        List<ConditionView> list=[];
        foreach(var r in _service.Values.OrderBy(x=>x.Id))
        {
            bool mobile=r.Bay==0;
            var b=mobile?null:_buildings[r.Id];
            if(b!=null&&(b.Owner!=actor.Value||Demolished(b.Id))||mobile&&FindBody(r.Id)?.Owner!=actor)continue;
            List<PartView> info=[];
            long den=Denominator(r,p);
            for(int i=0;i<4;i++)
            {
                int units=r.Kind=="plant"?ServiceUnits(i,b!.Level):mobile&&i>=2?1:0;
                if(units==0)continue;
                string item=Parts[i];
                long stock=b==null?0:_economy.Inventories[r.Bay].Free(item)+_economy.Inventories[b.Input].Free(item);
                long rate=units*(mobile?r.Kind=="vehicle"?800L*p.VehicleUse:p.MineUse:100L*p.PlantUse);
                if (r.Kind=="plant" && SupplyProfile!=null) rate=units*(long)(r.Load==0?200:r.Load);
                info.Add(new(item,stock,r.Used[i],r.Meter[i]/den,rate==0?-1:Math.Max(0,((stock+1)*den-r.Meter[i])/rate)));
            }
            list.Add(new ConditionView(r.Id,r.Kind,r.Bay,(int)((Scale-r.Damage)/1000),EfficiencyOf(r),r.Warning,[..info],r.Distance,r.Work)
            {
                WearInputs=WearInputs(r)
            });
        }
        return [..list];
    }
    private static long SpareIn(Inventory inv,string item)=>Math.Max(0,inv.Free(item));
    private long Issue(long from,long backup,string item,long count,long owner,long asset,string reason)
    {
        long first=Math.Min(count,SpareIn(_economy.Inventories[from],item));
        long second=backup==0?0:Math.Min(count-first,SpareIn(_economy.Inventories[backup],item));
        if(first+second==0)return 0;
        var tx=_economy.Begin(Tick);
        if(first>0)tx.RemoveFreeStock(from,item,first);
        if(second>0)tx.RemoveFreeStock(backup,item,second);
        tx.Commit();
        _flows[item].RecipeInput+=first+second;
        Emit(reason,owner,asset,item,first+second);
        return first+second;
    }
    private void Pack(ServiceRecord row,BuildingState b,string item,long quantity)
    {
        int per=EconomyRules.Industry!.PerBox(item,b.Level);
        if(per==0)return;
        int n=Array.IndexOf(PackItems,item);
        row.Packed[n]+=quantity;
        long need=row.Packed[n]/per;
        if(need==0)return;
        // Операция проверена до завершения партии. Все линии используют один остаток предприятия.
        long boxes=Issue(row.Bay,b.Input,"box",need,b.Owner,b.Id,"BoxesUsed");
        row.Packed[n]-=boxes*per;row.Boxes+=boxes;
    }
    private void ServiceAssets()
    {
        if(EconomyRules.Industry is not {} p)return;
        foreach(var b in _buildings.Values)
            if(!Demolished(b.Id)&&b.Type.Kind!=BuildingKind.Warehouse&&!_service.ContainsKey((false,b.Id)))RegisterBay(b);
        if(Tick==0)return;
        foreach(var id in _vehicles.Keys)MobileService(id);
        foreach(var id in _equipment.Keys)MobileService(id);
        foreach(var r in ServiceOrder())
        {
            if(r.Kind=="shop")continue;
            int use=r.Kind switch {"plant"=>p.PlantUse,"vehicle"=>p.VehicleUse,_=>p.MineUse};
            long den=Denominator(r,p);
            long activity,owner,store=0,backup=0;
            if(r.Kind=="plant")
            {
                var b=_buildings[r.Id];
                if(Demolished(b.Id))continue;
                owner=b.Owner;store=r.Bay;backup=b.Input;
                if(SupplyProfile!=null) {ServicePlant(b,r,p,den);continue;}
                // 20% постоянной части, при 50 очках выполненной работы расход равен норме.
                activity=20+160L*r.Points/100;
                r.Work+=r.Points;r.Points=0;
                for(int i=0;i<4;i++)r.Meter[i]+=activity*ServiceUnits(i,b.Level)*use;
            }
            else
            {
                if(FindBody(r.Id) is not {} body)continue;
                owner=body.Owner.Value;
                var cell=VehicleCargo(body).Position;
                long amount=r.Kind=="machine"?(_equipment[r.Id].Reason=="Working"?1:0):r.Travel;
                activity=amount>0?180:0;
                r.Distance+=r.Travel;r.Travel=0;r.Work+=amount;
                r.Meter[2]+=amount*use;r.Meter[3]+=amount*use;
                if(r.Meter[2]>=den||r.Meter[3]>=den)
                {
                    var site=_buildings.Values.Where(b=>b.Owner==owner&&!Demolished(b.Id)&&
                        b.Type.Kind!=BuildingKind.Shop&&b.Footprint.Any(c=>Manhattan(c,cell)<=1)).OrderBy(b=>b.Id).FirstOrDefault();
                    if(site!=null){store=site.Input;backup=_service.GetValueOrDefault((false,site.Id))?.Bay??0;}
                }
            }
            bool missing=false;
            for(int i=0;i<4;i++)
            {
                if(r.Meter[i]<den)continue;
                long q=store==0?0:Issue(store,backup,Parts[i],r.Meter[i]/den,owner,r.Id,"MaintenanceUsed");
                r.Used[i]+=q;r.Meter[i]-=q*den;
                missing|=r.Meter[i]>=den;
                if(q>0&&r.Damage>0)r.Repair=Math.Min(Scale,r.Repair+q*Scale/4);
            }
            if(missing)
            {
                if(++r.Warning==p.WarningTicks+1)Emit("MaintenanceDue",owner,r.Id);
                if(r.Warning>p.WarningTicks)r.Damage=Math.Min(Scale,r.Damage+activity*Scale/(180L*p.WearTicks));
            }
            else
            {
                r.Warning=0;
                long repair=Math.Min(r.Repair,Math.Min(r.Damage,Scale/p.RepairTicks));
                r.Repair-=repair;r.Damage-=repair;
                if(r.Damage==0)r.Repair=0;
            }
        }
    }
}
