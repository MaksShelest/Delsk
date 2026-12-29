using Simulation.Core;

namespace Agents.Algorithmic;

// Личная разовая покупка владельца. Снабженец не получает ни нового
// поручения, ни права превысить его предел на другие товары или запасы.
internal static class ServicePurchase
{
    // Одинаковое время работы оплачивается в обоих вариантах. Выигрыш
    // дополнительных партий оцениваем по марже после всех обычных затрат.
    // Брак считаем только на долю партий, общую обоим вариантам.
    internal static long AvoidedLoss(int condition,long active,long cycle,long profit,long inputs,
        int wearTicks,int repairTicks)
    {
        if (profit<=0 || active<cycle) return 0;
        long damage=10000-condition;
        Int128 value=0;
        for (long t=0;t<active;t++)
        {
            int overdue=(int)Math.Min(10000,damage+t*10000/wearTicks);
            int repaired=(int)Math.Max(0,damage-t*10000/repairTicks);
            int rate=SupplyRules.Efficiency(overdue);
            value+=(Int128)(SupplyRules.Efficiency(repaired)-rate)*profit*100+
                (Int128)(SupplyRules.Waste(overdue)-SupplyRules.Waste(repaired))*inputs*rate;
        }
        return (long)Int128.Min(long.MaxValue,value/(10000*cycle));
    }

    internal static void Review(Business b,Options options,Line line)
    {
        var o=b.O;
        if (b.Portfolio is not {Development:true} portfolio || !b.Settings.TradeEnabled ||
            line.Plant.Delegation is not {Policy:{Planned:true,Maintenance:true,Paused:false,Capital:true} policy} mandate ||
            !portfolio.OwnOrder(line.Id,mandate.Command) || b.Preparing(line) || line.Full ||
            !line.Workshop.Enabled || line.Service is not {Warning:>0} service ||
            o.Economics?.Industry is not {Supply:{} rules} industry || o.Retail is not {} market ||
            o.ProductionContent is not {} port || o.Fleet?.Vehicles.Any(v=>v.Vehicle.Driver==b.Actor)==true) return;
        // Выдача для единственного предприятия. Исключаем спор о получателе
        // и повторное зачисление продаж одному из нескольких цехов.
        if (b.Lines.Length!=1 || line.Paid<=line.Held ||
            portfolio.History.Find(x=>x.Id==line.Workshop.Id && x.Recipe==line.Recipe.Id)
                is not {Samples:>=5,Completed:>0} history) return;
        var missing=service.Parts.Where(p=>p.Due>p.Stock).ToArray();
        if (missing.Length!=1) return; // Иначе полное обслуживание после покупки невозможно.
        var part=missing[0];
        string item=part.Item;
        long q=part.Due-part.Stock;
        if (line.Recipe.Uses(item) || q>b.Room(b.Bag,item) || Broker.Pending(o,item) ||
            market.Waiting.Any(r=>r.Item==item && r.Remaining>0) ||
            market.Demand.Any(x=>x.Buyer==b.Actor && x.Item==item) ||
            o.Inventories.Any(i=>i.Id!=line.Input.Id && i.Id.Value!=service.Inventory && Business.Free(i,item)>0) ||
            o.OwnLogistics.Any(x=>x.Trip?.ItemId==item) ||
            market.Routes.Any(r=>!r.Paused && r.State!="Completed" &&
                r.Plan.Stops.Any(s=>s.Actions.Any(a=>a.Item==item)))) return;
        long kit=line.Recipe.Ingredients.Sum(i=>Math.Max(0,i.Quantity-Business.Free(line.Input,i.ItemId))*b.Volume(i.ItemId));
        long volume=q*b.Volume(item);
        if (line.Input.Capacity-line.Input.OccupiedVolume-line.Input.ReservedCapacity-kit<volume) return;

        // Данные о продажах охватывают четыре корзины по 250 тиков.
        // Горизонт ограничен загрузкой, оплаченными партиями без остатков
        // и сроком до одной следующей замены при работе линии.
        var paid=b.Memory.Paid(line.Product,b.Tick);
        long price=Math.Min(line.Price,paid.Minor/Math.Max(1,paid.Units));
        long inputs=line.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
        long profit=price*line.Recipe.OutputQuantity-line.BatchCost-inputs;
        long cycle=Flow.Ceil(line.Recipe.FullStaffTicks*100,Math.Max(1,line.Workshop.ProductivityPercent));
        long active=1000*Math.Min(history.Samples,history.Running+history.Completed)/history.Samples;
        active=Math.Min(active,rules.ServiceTicks/IndustrialRules.Upkeep(line.Plant.Level).First(x=>x.ItemId==item).Quantity);
        active=Math.Min(active,cycle*((line.Paid-line.Held)/line.Recipe.OutputQuantity));
        long avoided=AvoidedLoss(service.Condition,active,cycle,profit,inputs,industry.WearTicks,industry.RepairTicks);
        long funds=b.Cash-Math.Max(policy.ReserveMinor,Investment.WorkingCapital(b));
        if (Math.Min(funds,avoided)<=policy.CeilingMinor*q) return;

        long import=port.Rules.Imports.FirstOrDefault(x=>x.ItemId==item)?.UnitPriceMinor??0;
        long ceiling=Math.Max(import,b.Base(item)*b.Settings.MaximumBuyPriceBasisPoints/10000);
        bool covered=false;
        (string Goal,GameAction Action,long Cost,long Ticks,long Travel)? best=null;
        void Consider(string goal,long unit,long stock,Cell pickup,GameAction action)
        {
            if (unit<=0 || stock<=0) return;
            if (unit<=policy.CeilingMinor) { covered=true; return; }
            if (stock<q || unit>ceiling || b.Memory.Avoid(Options.PathKey(pickup),b.Tick)) return;
            long ticks=b.Travel(o.Participant.Position,pickup)+b.Travel(pickup,line.Input.Position)
                +2*Flow.Handling(b,volume)+b.Settings.DecisionIntervalTicks;
            if (ticks>=1000000) return;
            // Сравниваем с доступным личным получением. После оплаты
            // выдачу может, как обычно, забрать и назначенный снабженец.
            long travel=b.HaulTime(ticks);
            long expense=q*unit;
            if (expense+travel>=avoided || expense+travel>funds) return;
            if (best==null || expense+travel<best.Value.Cost+best.Value.Travel)
                best=(goal,action,expense,ticks,travel);
        }
        if (policy.Local && policy.Contracts && !market.Wholesale.IsDefault)
            foreach (var v in market.Wholesale)
            {
                var w=v.Order;
                if (w.Status!="Active" || w.Seller==b.Actor || w.Buyer!=0 && w.Buyer!=b.Actor ||
                    w.Item!=item || w.End<=b.Tick+1 || q<Math.Min(w.Minimum,w.Remaining) ||
                    policy.Supplier!=0 && policy.Supplier!=w.Seller) continue;
                Consider("WholesalePickup",w.Price,v.Available,w.Position,
                    new(ActionKind.CollectWholesale,ItemId:item,ContractId:w.Id,Quantity:q,Enabled:true));
            }
        if (policy.Local)
            foreach (var offer in market.Offers)
                if (offer.Seller!=b.Actor && offer.Shelf.Open && offer.Shelf.Item==item &&
                    (policy.Supplier==0 || policy.Supplier==offer.Seller))
                    Consider("BuyLocal",offer.Shelf.Price,offer.CanOrder,offer.Position,
                        new(ActionKind.BuyGoods,Building:new(offer.Shelf.Shop),ItemId:item,Quantity:q,UnitPriceMinor:offer.Shelf.Price));
        Consider("BuyImport",import,port.Imports.FirstOrDefault(x=>x.ItemId==item)?.Remaining??0,port.Terminal,
            new(ActionKind.BuyImport,ItemId:item,Quantity:q,MaximumPriceMinor:import));
        if (covered || best is not {} deal) return;
        options.Assess(line,deal.Goal,item,"","ServiceDebt",part.Due,q,deal.Cost/q,duration:deal.Ticks,
            opportunity:deal.Travel,profit:avoided-deal.Travel-deal.Cost,capital:deal.Cost);
        options.Add(line,deal.Goal,"ServiceDebt",item,part.Due,part.Stock,avoided-deal.Travel,deal.Cost,
            deal.Ticks,0,[deal.Action],key:$"service:{line.Id}:{item}:{deal.Goal}",weight:b.Settings.ProductionWeight);
    }
}
