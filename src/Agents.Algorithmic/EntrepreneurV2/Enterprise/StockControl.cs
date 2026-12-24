using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

internal static class StockControl
{
    internal static void Maintain(Business b,Options options,Line l,ControllerInventory bay,long travel)
    {
        if(b.Preparing(l) || l.Service is not {} service)return;
        long period=b.O.Retail!.Supply!.ServiceTicks;
        long lead=Math.Max(b.O.Economics!.Industry!.WarningTicks,travel+b.Settings.WageReviewTicks);
        long lines=b.Lines.Count(x=>x.Id==l.Id && x.Workshop.Enabled);
        foreach(var p in service.Parts)
        {
            if(p.Due==0 && (lines==0 || p.Ticks<0 || p.Ticks>lead))continue;
            long rate=IndustrialRules.Upkeep(l.Plant.Level).First(x=>x.ItemId==p.Item).Quantity;
            long need=p.Due+Math.Max(1,Ceil(rate*Math.Max(1,lines)*Math.Max(period,lead*2),period));
            long have=Free(bay,p.Item)+Free(l.Input,p.Item);
            if(have>=need || b.Room(bay,p.Item)==0)continue;
            long profit=Math.Max(0,l.Margin-l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId)));
            long loss=profit*Math.Min(Ceil(period,Cycle(l)),Ceil(l.Buyers,l.Recipe.OutputQuantity));
            long value=Math.Min(loss,Math.Max(1,need-have)*b.Base(p.Item)*2);
            if(value>0)Supply.Source(b,options,l,bay,p.Item,need-have,"PlantService",value,p.Due>0,have,p.Ticks);
        }
    }

    // Крайняя неполная коробка тоже расходует тару. Экономия не начисляется
    // за пустое место, если оно не освобождает рейс или фактический запас.
    internal static long Gain(long q,long unit,long capacity,int per,long roundTrip,long price,long spaceValue)
    {
        if(q<=0 || per<=0 || capacity<=0 || price<=0)return 0;
        long packed=SupplyRules.PackedVolume(q,unit);
        long trips=Ceil(q*unit,capacity)-Ceil(packed,capacity);
        return trips*roundTrip+spaceValue-Ceil(q,per)*price;
    }

    internal static long BoxCost(Business b,RecipeDefinition recipe,long wage,int level)
    {
        long material=recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
        return Ceil(Economics.Quote(b,recipe,wage,level,0,material,0,0).Cost,recipe.OutputQuantity);
    }

    internal static void Review(Business b,Options options)
    {
        var o=b.O;
        if(o.ProductionContent is not {} port || o.Retail?.Supply is not {} rules)return;
        foreach(var l in b.Lines.DistinctBy(x=>(x.Id,x.Product)))
        {
            int per=rules.PerBox(l.Product);
            if(per<=0 || l.Service==null || l.Buyers<=0)continue;
            var s=l.Output.Stock.FirstOrDefault(x=>x.ItemId==l.Product);
            if(s==null)continue;
            long q=Math.Min(l.Buyers,s.Quantity-s.Reserved-s.Packed);
            long count=Ceil(q,per);
            if(q<=0)continue;
            var bay=b.Store(new(l.Service.Inventory));
            long boxes=Free(bay,"box")+Free(l.Input,"box");
            var shop=o.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop);
            var stall=shop!=null?b.Store(shop.InputId):null;
            bool shelf=stall!=null && o.Retail.Offers.Any(x=>x.Seller==b.Actor && x.Shelf.Item==l.Product && x.Shelf.Open);
            long unit=b.Volume(l.Product);
            long packed=SupplyRules.PackedVolume(q,unit);
            long price=port.Rules.Imports.FirstOrDefault(x=>x.ItemId=="box")?.UnitPriceMinor??b.Base("box");
            long local=o.Retail.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Item=="box" && x.CanOrder>=count)
                .Select(x=>x.Shelf.Price+Ceil(LocalTrade.TimeCost(2*b.Travel(x.Position,l.Input.Position)),count))
                .DefaultIfEmpty(price).Min();
            long margin=Math.Max(0,l.Price-LocalTrade.Cost(b,l));
            long held=l.Full && b.Room(l.Output,l.Product)+(q*unit-packed)/unit>=l.Recipe.OutputQuantity
                ?Math.Min(l.Recipe.OutputQuantity,Math.Max(0,l.Buyers-l.Held)):0;
            if(shelf && stall!.Capacity-stall.OccupiedVolume-stall.ReservedCapacity>=packed)
                held=Math.Max(held,Math.Max(0,q-b.Room(stall,l.Product)));
            long distance=b.Travel(l.Output.Position,shelf?stall!.Position:port.Terminal);
            if(distance>=1000000)continue;
            long capacity=b.Bag.Capacity,trip=LocalTrade.TimeCost(2*distance);
            var job=o.OwnLogistics.FirstOrDefault(x=>x.VehicleId>0 && x.EnterpriseId==l.Plant.Id);
            if(job!=null && o.Fleet?.Vehicles.FirstOrDefault(v=>v.Vehicle.Id==job.VehicleId) is {} truck &&
               o.EmploymentGroups.FirstOrDefault(g=>g.Id==job.GroupId) is {} crew)
            {
                capacity=truck.Model.CapacityVolume;
                if(Ceil(q*unit,capacity)>Ceil(packed,capacity))
                {
                    var to=shelf?stall!.Position:port.Terminal;
                    if(Freight.Quote(b,l.Output.Position,to,truck.Model,job.VehicleId) is not {} a ||
                       Freight.Quote(b,to,l.Output.Position,truck.Model,job.VehicleId) is not {} z)continue;
                    trip=Economics.TransportPay(b,crew.WageMinor,1,a.Ticks+z.Ticks)+a.RoadMinor+z.RoadMinor+a.WearMinor+z.WearMinor;
                }
            }
            if(held==0 && Ceil(q*unit,capacity)<=Ceil(packed,capacity))continue;
            // Стоимость замещения своей тары учитывает сырьё и работу цеха.
            long own=b.Lines.Where(x=>x.Product=="box" && x.Workshop.Enabled)
                .Select(x=>BoxCost(b,x.Recipe,x.Group?.WageMinor??b.Settings.BaseWageMinor,x.Plant.Level))
                .DefaultIfEmpty(price).Min();
            long saved=Gain(q,unit,capacity,per,trip,Math.Min(own,Math.Min(price,local)),held*margin);
            if(saved<=0)continue;
            if(boxes<count)
            {
                long cost=(count-boxes)*Math.Min(local,price);
                if(saved>=LocalTrade.TimeCost(2*distance) && cost+b.Reserve<b.Cash &&
                    Gain(q,unit,capacity,per,trip,Math.Min(local,price),held*margin)>0)
                    Supply.Source(b,options,l,bay,"box",count-boxes,"VoluntaryBoxes",cost+saved,false,boxes);
                continue;
            }
            if(held>0 || capacity>=SupplyRules.PackedVolume(Math.Min(q,per),unit))
                options.Add(l,"SealLot","SpaceOrTrip",l.Product,q,count,saved,0,1,0,
                    [new(ActionKind.PackGoods,Source:l.Output.Id,ItemId:l.Product,Quantity:q,Enabled:true)]);
        }
    }
}
