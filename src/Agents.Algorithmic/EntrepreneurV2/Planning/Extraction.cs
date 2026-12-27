using Simulation.Core;
using static Agents.Algorithmic.Flow;
using static Agents.Algorithmic.Business;

namespace Agents.Algorithmic;

// Экономика дополнительной добычи. Базовое производство и его выручку
// повторно не засчитываем. Критерий — прирост доставленных полезных партий.
internal sealed record ExtractionCase(Cell Position,long PriceMinor,long Ready,long Owner,long Expected,
    long ExtraBatches,long OperatingMinor,long BenefitMinor,long Payback,long Spare,long AlternativeMinor);

internal static class Extraction
{
    internal static long UnitCost(Business b,string item,Cell at)
    {
        var m=b.O.Equipment.First(x=>x.Position==at && x.Deployed==true && x.ResourceItem==item);
        var spec=b.O.EquipmentTypes.First(t=>t.Id==m.TypeId).Levels.First(x=>x.Level==m.Level).ForResource(item);
        return Ceil(Economics.Payroll(b,spec.WageMinor,spec.CrewCapacity,spec.CycleTicks),spec.CycleQuantity);
    }

    internal static SitePlan? Planned(Business b,Line l,string item,VehicleModel model,EquipmentView owned)
    {
        if(b.Portfolio?.PlannedMine is not {} p || p.Plant!=l.Id || p.Model!=model.Id || p.Item!=item ||
            b.Tick-p.Tick>3000 || b.Memory.Avoid("deploy:"+Options.PathKey(p.Position),b.Tick) ||
            b.O.Equipment.Any(m=>m.Deployed==true && m.Position==p.Position))return null;
        var site=b.O.Resources.FirstOrDefault(x=>x.Position==p.Position && x.ItemId==item &&
            (x.Stock>x.Reserved || x.RegenerationQuantity>0));
        return site==null ? null : Resources.Access(b.O,site,owned.Position,model,owned.Id.Value);
    }

    internal static bool CanRepeat(Business b,Proposal p)
    {
        if(b.Portfolio is not {Stage:"E" or "F" or "G"} memory || p.Goal!="BuyMachine" || p.Site==null ||
           b.O.Equipment.Any(m=>m.Deployed==false || m.Position==p.Site))return false;
        var item=b.O.Resources.FirstOrDefault(x=>x.Position==p.Site)?.ItemId;
        return memory.Limits.Any(x=>x.Plant==p.Plant && x.Item==item && x.Reason=="ExtractionRate") &&
            b.O.Equipment.Where(x=>x.ResourceItem==item).All(x=>Free(b.Store(x.StorageId),item!)==0);
    }

    internal static void Consider(Business b,Line l,ConstraintSample c,long batch)
    {
        var o=b.O;
        if(!b.Settings.LogisticsEnabled || c.Paid<=0 || c.Cycles<2 || c.FillPercent>=85 || c.Produced<=0 ||
            c.Remote>0 || c.Elapsed<300 || c.Target<=0 || l.Full || l.Margin<=0 ||
            o.Fleet is not {} fleet || o.Economics?.Industry is not {Automation:true} industry ||
            !fleet.OwnRequests.IsEmpty || !fleet.CatalogWaits.IsDefaultOrEmpty ||
            o.Equipment.Any(m=>m.Deployed==false) || b.Memory.Proposals.Count>=32 || b.Preparing(l))return;
        var existing=o.Equipment.Where(m=>m.ResourceItem==c.Item && m.Mode==EquipmentMode.Automatic && m.Deployed==true).ToArray();
        if(existing.Length==0 || existing.Any(m=>m.ReasonCode is "NoOutputSpace" or "NoStaff" or "NoMoney"))return;
        var truck=o.OwnLogistics.FirstOrDefault(x=>x.EnterpriseId==l.Plant.Id && x.VehicleId>0);
        if(truck==null || fleet.Vehicles.FirstOrDefault(x=>x.Vehicle.Id==truck.VehicleId) is not {} carrier)return;
        long horizon=o.Economics.EnterpriseSupply?.InvestmentHorizonTicks??24000;
        long unit=b.Volume(c.Item);
        long capacity=carrier.Model.CapacityVolume/unit;
        long spare=c.Cycles*capacity*(100-c.FillPercent)*1000/(100*c.Elapsed);
        long need=Math.Min(spare,c.Target-Ceil(c.Produced*1000,c.Elapsed));
        if(need<=0 || capacity<2 || b.Room(l.Input,c.Item)<batch)return;
        var type=o.EquipmentTypes.First(t=>t.Id==existing[0].TypeId);
        var model=fleet.Models.FirstOrDefault(x=>x.EquipmentTypeId==type.Id && x.EquipmentLevel==1);
        if(model==null)return;
        var level=type.Levels.First(x=>x.Level==1).ForResource(c.Item);
        if(level.MinimumCrew>o.Unemployed)return;
        var access=Resources.Best(b,l,c.Item,model,null);
        if(access==null)return;
        long price=model.PriceMinor+access.Purchase;
        if(price+Investment.WorkingCapital(b)>b.Cash)return;
        var from=existing.MinBy(x=>b.Travel(x.Position,access.Site.Position))!;
        var home=l.Input.Position;
        // Для будущего проезда проверяется только право, которое даст покупка.
        var future=o with {Resources=[..o.Resources.Select(x=>x.Position==access.Site.Position?
            x with {Owner=o.Participant.Id}:x)]};
        long? Drive(Cell a,Cell z)=>MovementTiming.TryFreightTicks(future,a,z,carrier.Model,truck.VehicleId);
        if(Drive(from.Position,access.Site.Position) is not {} extra ||
           Drive(access.Site.Position,home) is not {} back || Drive(from.Position,home) is not {} direct)return;
        long owner=access.Walk+access.Drive+b.Travel(access.Site.Position,fleet.Dealer)+b.Settings.DecisionIntervalTicks*3;
        long ready=owner+o.Economics.Labor.StepTicks+(fleet.Stock.Any(x=>x.ModelId==model.Id)?0:Math.Max(0,fleet.NextSupplyTick-b.Tick));
        if(ready>=horizon)return;
        long gained=Math.Min(need*(horizon-ready)/1000,
            Resources.Yield(access.Site,b.Tick,ready,horizon,level.CycleQuantity,level.CycleTicks));
        long cycles=gained/batch;
        if(cycles==0)return;
        long detour=Math.Max(0,extra+back-direct);
        long loads=Ceil(gained,Math.Max(1,capacity*(100-c.FillPercent)/100));
        long wage=Economics.TransportPay(b,o.LogisticsRules.WageMinor,1,loads*detour+2*Ceil(gained*unit,
            fleet.LoadingRate(carrier.Model,carrier.Vehicle.HandlingLevel)));
        long work=Ceil(gained,level.CycleQuantity)*level.CycleTicks;
        long labor=Economics.Payroll(b,level.WageMinor,level.CrewCapacity,work);
        long wear=Ceil((b.Base("lubricant")+b.Base("spare"))*work*industry.MineUse,industry.MachineTicks*100L);
        long operating=wage+labor+wear;
        long margin=l.Margin-l.Recipe.Ingredients.Where(i=>i.ItemId!=c.Item).Sum(i=>i.Quantity*b.Base(i.ItemId));
        long manual=LocalTrade.TimeCost(gained*o.Map.HarvestTicksPerUnit+2*Ceil(gained*unit,b.Bag.Capacity)*b.Travel(home,access.Site.Position));
        long import=o.ProductionContent!.Rules.Imports.FirstOrDefault(x=>x.ItemId==c.Item)?.UnitPriceMinor??long.MaxValue;
        long outside=import==long.MaxValue ? manual : Math.Min(manual,import*gained+LocalTrade.TimeCost(
            2*Ceil(gained*unit,b.Bag.Capacity)*b.Travel(home,o.ProductionContent.Terminal)));
        foreach(var x in o.Retail!.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Item==c.Item && x.CanOrder>=batch))
            outside=Math.Min(outside,x.Shelf.Price*gained+LocalTrade.TimeCost(
                2*Ceil(gained,Math.Min(x.CanOrder,b.Bag.Capacity/unit))*b.Travel(home,x.Position)));
        long benefit=Math.Min(margin*cycles,outside)-operating;
        long after=benefit*80/100-LocalTrade.TimeCost(owner);
        long payback=after>0?ready+Ceil(price*(horizon-ready),after):long.MaxValue;
        bool buy=after>price && payback<horizon;
        b.Portfolio!.Report?.Invoke(new(b.Tick,b.Actor,"ExtraMachine",buy?"candidate":"declined",
            buy?"ExtractionRate":"Payback",l.Id,c.Item,new ExtractionCase(access.Site.Position,price,ready,
                owner,gained,cycles,operating,benefit,payback,spare,outside),true));
        if(buy)b.Memory.Proposals.Add(new(l.Id,"BuyMachine",l.Product,model.Id,access.Site.Position,price,benefit,horizon,20)
            {Entry=new(ready,owner,ready+level.CycleTicks,c.Produced/batch,cycles,operating)});
    }
}
