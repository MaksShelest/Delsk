using Simulation.Core;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

// Один новый корпус. Наличие работающей машины у другого корпуса не
// означает, что она сможет обслуживать ещё один график.
internal sealed record EntryTransport(string Mode,long Capital,long Owner,long Crew,long Payroll,
    long Running,long Setup,long Duration,long Working,long Net,string Reason);

internal sealed partial class GrowthMemory
{
    internal static string EntryConstraint(long capital,long reserve,long cash,long owner,long free,
        long workers,long available,long duration,long net) =>
        capital+reserve>cash ? "WorkingReserve" : workers>available ? "Hiring" : duration>1000 ? "VehicleCapacity" :
        owner>free ? "OwnerCapacity" : net<=0 ? "DeliveryMargin" : "Feasible";

    private static EntryTransport? Organise(Business b,RecipeDefinition r,ControllerBuildingLevel level,
        Stream target,long capital,long reserve,long setup,long horizon,long own,long free)
    {
        var o=b.O;
        var port=o.ProductionContent!;
        var retail=o.Retail!;
        var living=b.Living!;
        var staff=o.LogisticsRules;
        var item=r.OutputItem;
        long output=r.OutputQuantity*target.Batches;
        long sold=Math.Min(output,target.Demand);
        if (sold<=0 || r.RequiredStaff>level.StaffCapacity) return null;
        // Предварительная смета одного доступного участка. Покупка проходит
        // обычный выбор места и повторную проверку права на участок в Core.
        var site=o.Plots.Where(p=>p.BuildingId==null && p.ExpansionFor==null &&
            (p.OwnerId==null || p.OwnerId==o.Participant.Id) && (p.ReservedBy==null || p.ReservedBy==o.Participant.Id) &&
            o.Development!.BuildAnchors.Contains(p.Position))
            .OrderBy(p=>p.OwnerId==null).ThenBy(p=>Math.Abs(p.Position.X-port.Terminal.X)+Math.Abs(p.Position.Z-port.Terminal.Z))
            .ThenBy(p=>p.Id.Value).FirstOrDefault();
        if (site==null) return null;
        long invested=capital-staff.PurchasePriceMinor;
        var legs=new List<(Cell At,long Quantity,long Size)>();
        long raw=0;
        foreach(var part in r.Ingredients)
        {
            long quantity=target.Batches*part.Quantity;
            long ask=Import(b,part.ItemId);
            var offer=retail.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Item==part.ItemId &&
                x.CanOrder>=quantity && x.Shelf.Price<=ask).OrderBy(x=>x.Shelf.Price).ThenBy(x=>x.Shelf.Shop).FirstOrDefault();
            if (offer==null && !port.Imports.Any(x=>x.ItemId==part.ItemId && x.Remaining>=quantity)) return null;
            legs.Add((offer?.Position??port.Terminal,quantity,b.Volume(part.ItemId)));
            raw+=quantity*(offer?.Shelf.Price??ask);
        }
        var shop=retail.Offers.FirstOrDefault(x=>x.Seller==b.Actor && x.Shelf.Open && x.Shelf.Item==item);
        long price=target.Revenue/sold;
        long used=Math.Min(sold,own);
        long revenue=(sold-used)*price;
        var quote=Economics.Quote(b,r,level.WageMinor,level.Level,0,0,0,0);
        long costs=quote.Cost*target.Batches+raw+Economics.Tax(b,revenue,item=="spare");
        long inflow=revenue+used*SupplyPrice(b,item);
        long working=reserve+costs;
        long visits=b.Settings.DecisionIntervalTicks;
        var home=site.Position;
        long Walk(Cell at,long units,long size,long cap)
        {
            if(units==0) return 0;
            if(size>cap) return 1000000;
            return (b.Travel(home,at)+b.Travel(at,home))*Ceil(units,cap/size)+2*Handling(b,units*size);
        }
        var outlet=shop?.Position??port.Terminal;
        long walks=legs.Sum(l=>Walk(l.At,l.Quantity,l.Size,b.Bag.Capacity));
        // Запчасти можно забирать непосредственно с выхода по открытому опту.
        // Свою долю везём к собственному потребителю и учитываем эту поездку.
        bool pickup=b.Development && item=="spare" && b.Settings.TradeEnabled && price>=b.Base(item)*95/100;
        long sales=pickup ? b.Lines.DistinctBy(x=>x.Id).Where(x=>x.Service?.Parts.Any(p=>p.Item==item)==true)
            .Select(x=>Walk(x.Input.Position,used,b.Volume(item),b.Bag.Capacity)).DefaultIfEmpty().Max() :
            Walk(outlet,sold,b.Volume(item),b.Bag.Capacity);
        if (pickup) inflow=revenue*95/100+used*SupplyPrice(b,item);
        if (walks>=1000000 || sales>=1000000) return null;
        EntryTransport? best=null;
        long bestValue=0;
        void Consider(string mode,long extra,long owner,long hired,long running,int crew,long ready)
        {
            long wages=Economics.TransportPay(b,staff.WageMinor,crew,hired);
            long net=inflow-costs-wages-running-b.HaulTime(owner);
            long fixedCost=invested+extra;
            string reason=EntryConstraint(fixedCost,working+wages+running,b.Cash,owner,free,
                r.RequiredStaff+crew,o.Unemployed,hired,net);
            var t=new EntryTransport(mode,fixedCost,owner,crew,wages,running,setup+ready,hired,
                working+wages+running,net,reason);
            b.Portfolio!.Report?.Invoke(new(b.Tick,b.Actor,"EntryTransport",reason=="Feasible"?"candidate":"declined",
                reason,0,item,new {Plan=t,Source=legs[0].At,Site=site.Id.Value,Outlet=outlet,Free=free,
                    Raw=raw,Revenue=revenue,Own=used,Batches=target.Batches},true));
            long value=net*Math.Max(0,horizon-t.Setup-level.ConstructionTicks)/1000-fixedCost;
            if(reason=="Feasible" && value>bestValue) { best=t; bestValue=value; }
        }
        Consider("Owner",0,walks+sales+visits,0,0,0,0);
        if(!b.Settings.LogisticsEnabled || !living.DelegatePurchases || raw>living.PurchasingMinor) return best;
        long supply=legs.Sum(l=>Walk(l.At,l.Quantity,l.Size,staff.CargoCapacity));
        long delivery=Walk(outlet,sold,b.Volume(item),staff.CargoCapacity);
        long hire=o.Economics!.Labor!.StepTicks;
        Consider("Supply",staff.PurchasePriceMinor,sales+visits,supply,0,staff.CrewCapacity,hire);
        // Поручение умеет пополнять открытую полку. Для экспорта нет
        // гарантированного покупателя и автоматической доставки к сроку.
        if(shop==null || own!=0 || shop.PaidVolume==0) return best;
        Consider("Both",staff.PurchasePriceMinor,visits,supply+delivery,0,staff.CrewCapacity,hire);
        if(!living.DelegateFleet || o.Fleet is not {} fleet || !fleet.OwnRequests.IsEmpty ||
            !fleet.CatalogWaits.IsDefaultOrEmpty || fleet.Vehicles.Any(v=>v.Logistics.Value==0 && v.Model.EquipmentTypeId==null)) return best;
        foreach(var model in fleet.Models.Where(m=>m.EquipmentTypeId==null && !m.MaterialsOnly &&
            fleet.Stock.Any(s=>s.ModelId==m.Id) && m.PriceMinor+invested+working<=b.Cash).OrderBy(m=>m.PriceMinor).Take(2))
        {
            long ticks=0,fees=0;
            foreach(var leg in legs.Append((At:outlet,Quantity:sold,Size:b.Volume(item))))
            {
                if(model.CapacityVolume<leg.Size || Freight.Quote(b,home,leg.At,model) is not {} outward ||
                    Freight.Quote(b,leg.At,home,model) is not {} back) {ticks=1000000;break;}
                long trips=Ceil(leg.Quantity,model.CapacityVolume/leg.Size);
                ticks+=trips*(outward.Ticks+back.Ticks+2*Ceil(Math.Min(model.CapacityVolume,
                    leg.Quantity*leg.Size),fleet.LoadingRate(model,0)));
                fees+=trips*(outward.WearMinor+back.WearMinor+outward.RoadMinor+back.RoadMinor);
            }
            Consider(model.Id,model.PriceMinor,visits,ticks,fees,1,hire+2*b.Settings.DecisionIntervalTicks);
        }
        return best;
    }
}
