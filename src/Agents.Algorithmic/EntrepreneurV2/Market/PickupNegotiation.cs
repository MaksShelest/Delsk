using Simulation.Core;

namespace Agents.Algorithmic;

// Автозаказ цеха публикует спрос, но работает только с уже принятыми офертами.
// Владелец отдельно оценивает ответ поставщика, даже если ручное снабжение
// этой линии выключено. Подписание не списывает денег и не блокирует запас.
internal static class PickupNegotiation
{
    internal static void Respond(Business b,Options options)
    {
        var market=b.O.Retail!;
        var port=b.O.ProductionContent!;
        foreach (var view in market.Wholesale)
        {
            var w=view.Order;
            if (w.Status!="Offered" || w.Buyer!=b.Actor || w.End<=b.Tick+1) continue;
            var need=market.Demand.Where(d=>d.Buyer==b.Actor && d.Item==w.Item && d.Funded>0)
                .MaxBy(d=>d.Funded);
            var line=b.Lines.FirstOrDefault(l=>l.Workshop.Enabled && !l.Full && l.Recipe.Uses(w.Item) &&
                l.Plant.Delegation?.Policy is {Paused:false,Supply:true,Local:true,Contracts:true} policy &&
                (policy.Supplier==0 || policy.Supplier==w.Seller));
            if (line?.Plant.Delegation is not {} work) continue;
            var mandate=work.Policy;
            if (need==null)
            {
                if (b.Tick-w.Start>=b.Living!.ReviewTicks && market.Waiting.Any(r=>r.Item==w.Item))
                    options.Decline(w,"AlreadyPurchased");
                continue;
            }
            long funds=Math.Min(mandate.BudgetMinor,Math.Max(0,b.Cash-Math.Max(b.Reserve,mandate.ReserveMinor)));
            long units=Math.Min(funds/w.Price,Math.Min(w.Remaining,Math.Min(need.Funded,b.Room(line.Input,w.Item))));
            if (units<w.Minimum || w.Price>Math.Min(need.Ceiling,mandate.CeilingMinor))
            {
                options.Decline(w,units<w.Minimum?"MinimumLot":"BudgetOrCeiling");
                continue;
            }
            // По объявлению остаток не гарантирован. Посчитаем один оплачиваемый
            // рейс свободной бригады. Другие очереди и текущие рейсы не прерываем.
            long volume=units*b.Volume(w.Item);
            var team=b.O.OwnLogistics.Where(x=>x.EnterpriseId==line.Plant.Id && x.InboundEnabled &&
                x.Trip==null && x.Queue.Length<64 && b.O.Inventories.Any(i=>i.Id==x.CargoInventory &&
                    i.Capacity-i.OccupiedVolume-i.ReservedCapacity>=volume))
                .Select(x=>(Job:x,Group:b.O.EmploymentGroups.FirstOrDefault(g=>g.Id==x.GroupId)))
                .Where(x=>x.Group is {Ready:true} && x.Job.VehicleId==0)
                .OrderBy(x=>x.Group!.WageMinor*x.Group.Capacity).ThenBy(x=>x.Job.Id.Value).FirstOrDefault();
            if (team.Group==null) continue;
            var home=b.O.Inventories.First(x=>x.Id==team.Job.SourceInventory).Position;
            long time(Cell from)=>b.Travel(home,from)+b.Travel(from,line.Input.Position)+
                b.Travel(line.Input.Position,home)+2*Flow.Handling(b,volume);
            long landed(Cell from,long price)=>price*units+
                Economics.TransportPay(b,team.Group.PendingWageMinor??team.Group.WageMinor,team.Group.Capacity,time(from));
            long outside=market.Offers.Where(x=>x.Seller!=b.Actor && (mandate.Supplier==0 || x.Seller==mandate.Supplier) && x.Shelf.Open && x.Shelf.Item==w.Item && x.CanOrder>=units)
                .Select(x=>landed(x.Position,x.Shelf.Price)).DefaultIfEmpty(long.MaxValue).Min();
            if (mandate.Capital && port.Imports.Any(x=>x.ItemId==w.Item && x.Remaining>=units) &&
                port.Rules.Imports.FirstOrDefault(x=>x.ItemId==w.Item) is {} quote)
                outside=Math.Min(outside,landed(port.Terminal,quote.UnitPriceMinor));
            foreach (var other in market.Wholesale.Where(x=>x.Order.Item==w.Item && x.Order.Seller!=b.Actor &&
                (mandate.Supplier==0 || x.Order.Seller==mandate.Supplier) && x.Available>=units && Math.Min(x.Order.Minimum,x.Order.Remaining)<=units && x.Order.End>b.Tick+time(x.Order.Position)))
                outside=Math.Min(outside,landed(other.Order.Position,other.Order.Price));
            long cost=landed(w.Position,w.Price);
            if (cost>funds) continue;
            long value=Math.Min(Math.Min(need.Ceiling,mandate.CeilingMinor)*units,outside);
            if (b.Tick+time(w.Position)+1>=w.End || cost>=value)
            {
                // Наличие более дешёвой альтернативы может измениться до срока.
                // Не закрываем предложение, пригодное для личного самовывоза.
                if (b.Tick+time(w.Position)+1>=w.End) options.Decline(w,"PickupDeadline");
                continue;
            }
            options.Add(line,"AcceptWholesale","DelegatedPickup",w.Item,need.Funded,units,value,cost,time(w.Position)+1,0,
                [new(ActionKind.AcceptWholesale,ContractId:w.Id)],key:"accept:"+w.Id);
        }
    }
}

internal sealed partial class Options
{
    private Intent? decline;
    internal void Decline(WholesaleOrder order,string reason)
    {
        // Отказ в свободное окно. Выдуманного дохода за отрицательный ответ нет.
        decline??=new("DeclineWholesale","decline:"+order.Id,
            [new(ActionKind.EndWholesale,ContractId:order.Id)],
            new(order.Plant,0,order.Item,reason,order.Minimum,order.Remaining,0,0,1,0,0,
                b.Memory.Strategy,b.Memory.Review,0,b.Memory.StrategyAt,[]),null);
    }
}
