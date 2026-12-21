using Simulation.Core;

namespace Agents.Algorithmic;

internal sealed record PlanEstimate(string Order,string? Excluded,long End=0,long PaidAt=0,long Gross=0,long Costs=0,
    long Minimum=0,long Idle=0,long Stock=0,long Inputs=0,long Unsettled=0,long AtReview=0,long Contested=0,
    long Units=0,long Exposure=0,long OwnerTicks=0,long FirstArrival=0)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long FirstPaidAt { get; init; }
    public long Flow=>Gross-Costs;
    public long Downside=>Flow-Contested;
}

internal sealed record PlanComparison(long Tick,long Actor,long Plant,long Workshop,string Item,string Original,
    string Supply,long Horizon,long ReviewAt,PlanEstimate First,PlanEstimate Second,PlanEstimate? Wait,
    string Selected,string Reason,long Deadline,long ExpectedArrival)
{
    public string Constraint { get; init; } = "";
    public string Source { get; init; } = "";
    public int Sources { get; init; } = 1;
    internal PlanEstimate Chosen => Selected=="P2" ? Second : Selected=="P3" ? Wait! : First;
}

// Только альтернативы на одном наблюдении и одного предприятия. План не отправляет команды.
internal static class OrderPlanner
{
    internal static bool IsSupply(Intent p,Intent haul) => p.Details.Plant==haul.Details.Plant &&
        p.Details.Constraint=="MissingInput" && p.Goal is "Harvest" or "OwnSupply" or "CollectPaid" or "DeliverInput";

    internal static string Prefer(PlanEstimate sale,PlanEstimate supply)
    {
        if (sale.Excluded!=null || supply.Excluded!=null) return "P0";
        if (supply.Downside<sale.Downside) return "P1";
        if (supply.Flow>sale.Flow && supply.Unsettled<=sale.Unsettled) return "P2";
        // Освободившиеся тики не создают доход. При равной оплате допускаем только
        // физическое доминирование с тем же запасом и меньшей остановкой.
        return supply.Flow==sale.Flow && supply.Stock==sale.Stock && supply.Inputs==sale.Inputs &&
            supply.Idle<sale.Idle && supply.End<sale.End && supply.OwnerTicks<sale.OwnerTicks &&
            supply.Unsettled<=sale.Unsettled ? "P2" : "P1";
    }

    internal static PlanComparison Compare(Business b,Intent haul,Intent supply,bool allowWait,bool calibrated=false)
    {
        var d=haul.Details;
        var line=b.Lines.FirstOrDefault(x=>x.Id==d.Plant && x.Product==d.Item && x.Recipe.Uses(supply.Details.Item));
        long review=Math.Max(b.Settings.DecisionIntervalTicks,Math.Max(d.Duration,supply.Details.Duration));
        long horizon=Math.Max(1,b.O.CapitalOffers.Where(x=>x.ItemId==d.Item && x.ExpiresAtTick>x.CreatedTick)
            .Select(x=>x.ExpiresAtTick!.Value-x.CreatedTick).DefaultIfEmpty(b.CrisisTicks).Max());
        horizon=Math.Min(600,Math.Max(b.CrisisTicks,horizon));
        review=Math.Min(review,horizon);
        long deadline=0,arrival=0;
        PlanComparison Result(PlanEstimate first,PlanEstimate second,PlanEstimate? wait,string selected,string why) =>
            new(b.Tick,b.Actor,d.Plant,line?.Workshop.Id??d.Workshop,d.Item,haul.Goal,supply.Goal,horizon,review,
                first,second,wait,selected,why,deadline,arrival) {Constraint=d.Constraint, Source=supply.Key};
        PlanComparison Skip(string why)=>Result(new("P1",why),new("P2",why),null,"P0",why);
        try
        {
            if (line==null || b.O.ProductionContent==null || haul.Goal!="HaulOutput" ||
                !IsSupply(supply,haul) || !line.Workshop.Enabled || b.Preparing(line) ||
                supply.Steps.LastOrDefault() is not {Kind:ActionKind.Transfer} delivery ||
                delivery.Destination!=line.Input.Id || delivery.Quantity<=0) return Skip("Unsupported");
            if (b.Cash<b.Reserve || b.O.OwnDeliveryContracts.Any(x=>x.Supplier==b.O.Participant.Id &&
                x.UnprovidedQuantity>0 && x.DeadlineTick<=b.Tick+horizon)) return Skip("Commitment");
            if (b.Lines.Any(x=>x.Input.Id==line.Input.Id && x.Workshop.Id!=line.Workshop.Id &&
                x.Workshop.Enabled && x.Recipe.Uses(delivery.ItemId))) return Skip("SharedInput");
            if (line.Workshop.Staff<line.Recipe.MinimumStaff || line.Blocker=="NoBoxes") return Skip("WorkforceOrBoxes");
            if (b.O.Economics?.Industry?.PerBox(line.Product,line.Plant.Level)>0)
            {
                long boxes=Business.Free(line.Input,"box")+(line.Service is {} s?Business.Free(b.Store(new(s.Inventory)),"box"):0);
                if (boxes<Flow.Ceil(line.Recipe.OutputQuantity*(line.InProcess?2:1),
                    b.O.Economics.Industry.PerBox(line.Product,line.Plant.Level))) return Skip("Packaging");
            }
            if (b.Bag.OccupiedVolume!=0 && supply.Goal!="DeliverInput") return Skip("Occupied");
            var part=line.Recipe.Ingredients.First(x=>x.ItemId==delivery.ItemId);
            long stock=Business.Free(line.Input,part.ItemId);
            deadline=Flow.Remaining(line)+stock/part.Quantity*Flow.Cycle(line);
            var legs=new Dictionary<(Cell,Cell),long>();
            var stores=new[]{b.Bag,line.Input,line.Output}.ToList();
            var pickup=supply.Steps.FirstOrDefault(x=>x.Kind==ActionKind.Transfer && x.Destination==b.Bag.Id);
            if (pickup!=null) stores.Add(b.Store(pickup.Source));
            var items=line.Recipe.Ingredients.Select(x=>x.ItemId).Append(line.Product).Distinct().ToArray();
            if (items.Length>8) return Skip("Budget");
            var positions=stores.DistinctBy(x=>x.Id).SelectMany(s=>items.Select(i=>
                new Position(s.Id.Value,i,Business.Free(s,i),b.Volume(i),s.Capacity-s.OccupiedVolume-s.ReservedCapacity,
                    s.ReservedCapacity))).ToArray();
            var orders=b.Orders(line.Product).Where(x=>x.Position==b.O.ProductionContent.Terminal).Take(4).ToArray();
            if (orders.Length==0) return Skip("NoVisibleOrder");
            var context=new Schedule(b,line,supply,delivery,positions,legs,orders,review,horizon,calibrated);
            var first=context.Run("P1");
            var second=context.Run("P2");
            arrival=context.Delivery;
            string selected=Prefer(first,second);
            PlanEstimate? wait=null;
            if (allowWait && line.InProcess && Flow.Remaining(line)<=b.Settings.DecisionIntervalTicks)
            {
                wait=context.Run("P3");
                if (wait.Excluded==null && first.Excluded==null && wait.Downside>=first.Downside &&
                    (wait.Flow>first.Flow || wait.Flow==first.Flow && wait.Stock==first.Stock && wait.End<first.End &&
                        wait.OwnerTicks<first.OwnerTicks) && (second.Excluded!=null || wait.Flow>second.Flow)) selected="P3";
            }
            string why=selected switch
            {
                "P2"=>second.Flow>first.Flow?"HigherNet":"ShorterCycle",
                "P3"=>"BatchDue",
                "P1"=>second.Contested>first.Contested?"OrderRisk":"KeepSale",
                _=>first.Excluded??second.Excluded??"NoAdvantage"
            };
            return Result(first,second,wait,selected,why);
        }
        catch (OverflowException) { return Skip("Overflow"); }
    }

    // Границы — тики от момента выбора. Один новый комплект и максимум две отправки.
    private sealed class Schedule(Business b,Line l,Intent supply,GameAction delivery,Position[] positions,
        Dictionary<(Cell,Cell),long> legs,CapitalOfferView[] orders,long review,long horizon,bool calibrated)
    {
        internal long Delivery { get; private set; }
        private readonly Occupation[] owner=[new(Slot.Owner,b.Actor)];
        private readonly Occupation[] workshop=[new(Slot.Workshop,l.Workshop.Id)];
        private Goods Lot(ControllerInventory store,string item,long count,bool hold=false) =>
            new(store.Id.Value,item,count,b.Volume(item),hold);
        internal PlanEstimate Run(string order)
        {
            var calendar=new ResourceCalendar(b.Cash,b.Reserve,horizon,positions);
            var o=b.O;
            var here=o.Participant.Position;
            var r=l.Recipe;
            long firstPaid=0, firstArrival=0, time=0, paid=0, contested=0, units=0, early=0, working=0, exposure=0;
            int carry=o.Retail?.TaxCarry??0;
            long[] remaining=orders.Select(x=>Math.Max(0,x.RemainingQuantity-(calibrated?x.RequestedQuantity:0))).ToArray();
            long command=calibrated?1:0;
            string product=l.Product,item=delivery.ItemId;
            long q=delivery.Quantity, output=Business.Free(l.Output,product);
            PlanEstimate Fail(string reason)=>new(order,calendar.Error??reason);
            bool Work(OperationKind kind,long ticks,Goods[]? take=null,Goods[]? give=null)
            {
                long start=time;
                // Перемещение и сбор начинаются на следующем тике. Handling уже включает подачу.
                if (kind is OperationKind.Move or OperationKind.Harvest) ticks+=command;
                time+=Math.Max(1,ticks);
                working+=time-start;
                return calendar.Add(new(kind,start,time,owner,take??[],give??[],[],
                    Confirmation:kind==OperationKind.Move?"Position":"Stock",CancelIf:"Rejected"));
            }
            long TimeTo(Cell from,Cell target)
            {
                if (from==target) return 0;
                if (legs.TryGetValue((from,target),out long travel)) return travel;
                if (legs.Count>=12) return -1;
                return legs[(from,target)]=b.Travel(from,target);
            }
            bool Move(Cell target)
            {
                if (here==target) return true;
                long travel=TimeTo(here,target);
                here=target;
                return travel is >=0 and <=1000000 && Work(OperationKind.Move,travel);
            }
            bool Restock()
            {
                if (supply.Goal=="Harvest")
                {
                    var site=supply.Steps.FirstOrDefault(x=>x.Kind==ActionKind.MoveTo)?.Target??o.Participant.Position;
                    if (supply.Steps[0].Kind==ActionKind.Harvest) site=o.Participant.Position;
                    if (!o.Resources.Any(x=>x.Position==site && x.ItemId==item && x.Stock-x.Reserved>=q && Execution.Manual(o,x))
                        || !Move(site) || !Work(OperationKind.Harvest,q*o.Map.HarvestTicksPerUnit,[],[Lot(b.Bag,item,q)])) return false;
                }
                else if (supply.Goal!="DeliverInput")
                {
                    var pickup=supply.Steps.FirstOrDefault(x=>x.Kind==ActionKind.Transfer && x.Destination==b.Bag.Id);
                    if (pickup==null) return false;
                    var source=b.Store(pickup.Source);
                    if (!Move(source.Position) || !Work(OperationKind.Collect,Flow.Handling(b,q*b.Volume(item)),
                        [Lot(source,item,q)],[Lot(b.Bag,item,q)])) return false;
                }
                if (!Move(l.Input.Position) || !Work(OperationKind.Deliver,Flow.Handling(b,q*b.Volume(item)),
                    [Lot(b.Bag,item,q)],[Lot(l.Input,item,q)])) return false;
                Delivery=time;
                return true;
            }
            bool Produce(long start,long ticks,bool active)
            {
                long wage=l.Workshop.BatchWageMinor??l.Group?.WageMinor??b.Settings.BaseWageMinor;
                long energy=active && l.Workshop.WorkRequired>0?r.EnergyPerBatchMinor-
                    (long)((Int128)r.EnergyPerBatchMinor*l.Workshop.WorkDone/l.Workshop.WorkRequired):r.EnergyPerBatchMinor;
                int staff=o.Economics?.Workshops?.StaffLimit==null?l.Workshop.Staff:Math.Min(r.RequiredStaff,l.Workshop.Staff);
                long cost=Economics.Payroll(b,wage,staff,ticks)+energy;
                if (start<=review) early-=cost;
                return calendar.Add(new(OperationKind.Produce,start,start+ticks,workshop,
                    active?[]:r.Ingredients.Select(x=>Lot(l.Input,x.ItemId,x.Quantity)).ToArray(),
                    [Lot(l.Output,product,r.OutputQuantity,true)],[new(start,Expense:cost)],
                    Confirmation:"CompletedBatches",CancelIf:"StaffOrInputs"));
            }
            bool Sell(long count,bool optional=false)
            {
                long load=Math.Min(b.Room(b.Bag,product),Math.Min(count,remaining.Sum()));
                if (load<=0) return optional;
                // Не обнуляем первую оплату из-за невозможности следующей. Ограничиваем
                // погрузку теми заявками, до которых успеем даже с полной партией.
                long approach=TimeTo(here,l.Output.Position);
                long trip=TimeTo(l.Output.Position,o.ProductionContent!.Terminal);
                if (approach is <0 or >1000000 || trip is <0 or >1000000) return false;
                long arrival=time+approach+Flow.Handling(b,load*b.Volume(product))+trip+
                    (approach>0?command:0)+(trip>0?command:0);
                long budget=load;
                for (int i=0;i<orders.Length && budget>0;i++)
                {
                    if (remaining[i]<=0) continue;
                    var offer=orders[i];
                    long expiry=(offer.ExpiresAtTick??long.MaxValue)-b.Tick;
                    long close=offer.CutoffTick is {} cutoff ? cutoff-b.Tick : Math.Min(expiry,arrival+command+o.Map.TradeWindowTicks);
                    if (arrival>=close || arrival>=expiry || close>horizon || close>expiry) continue;
                    budget-=Math.Min(remaining[i],budget);
                    arrival=close;
                }
                load-=budget;
                if (load==0) return optional;
                if (!Move(l.Output.Position) || !Work(OperationKind.Haul,Flow.Handling(b,load*b.Volume(product)),
                    [Lot(l.Output,product,load)],[Lot(b.Bag,product,load)]) || !Move(o.ProductionContent!.Terminal)) return false;
                if (firstArrival==0) firstArrival=time;
                long left=load;
                for (int i=0;i<orders.Length && left>0;i++)
                {
                    var offer=orders[i];
                    long n=Math.Min(remaining[i],left);
                    long expires=(offer.ExpiresAtTick??long.MaxValue)-b.Tick;
                    long until=offer.CutoffTick is {} cutoff?cutoff-b.Tick:expires;
                    if (n==0 || until<=time || expires<=time) continue;
                    long close=offer.CutoffTick==null?Math.Min(expires,time+command+o.Map.TradeWindowTicks):until;
                    if (close>horizon || close>expires) continue;
                    long gross=n*offer.UnitPriceMinor;
                    var tax=o.Economics?.Industry?.TaxOn(gross,carry)??(0L,0);
                    carry=tax.Item2;
                    if (!calendar.Add(new(OperationKind.Sell,time,time+1,owner,[Lot(b.Bag,product,n)],[],[],
                        expires,"Allocated","LostOrder",true,offer.Id,offer.RemainingQuantity)) ||
                        !calendar.Add(new(OperationKind.Settlement,time+1,close,[],[],[],
                        [new(close,gross,tax.Item1)],until,"PaidSale","NoAllocation",true,Offered:n))) return false;
                    exposure+=time*n;
                    var supplyHistory=b.Memory.Supplies.FirstOrDefault(x=>x.Plant==l.Id && x.Item==item);
                    long lag=supplyHistory is {Trips:>0}?Flow.Ceil(supplyHistory.AbsoluteError,supplyHistory.Trips):0;
                    if (offer.RequestedQuantity>0 || time+lag+1>=until) contested+=gross-tax.Item1;
                    if (close<=review) early+=gross-tax.Item1;
                    if (calibrated && firstPaid==0) firstPaid=close;
                    paid=close;
                    units+=n;
                    working++;
                    time=close;
                    left-=n;
                    remaining[i]-=n;
                }
                output-=load-left;
                return left==0;
            }
            long ready=Flow.Remaining(l);
            if (l.InProcess && !Produce(0,ready,true)) return Fail("Batch");
            if (order=="P3")
            {
                if (!calendar.Add(new(OperationKind.Wait,0,ready,[],[],[],[],Confirmation:"Batch"))) return Fail("Wait");
                time=ready;
            }
            if (order!="P2" && !Sell(output+(order=="P3"?r.OutputQuantity:0))) return Fail("ExpiredOrPartial");
            if (!Restock()) return Fail("SourceOrRoute");
            long start=Math.Max(time,ready);
            long done=start+Flow.Cycle(l);
            if (!Produce(start,done-start,false)) return Fail("Batch");
            output+=r.OutputQuantity*(l.InProcess?2:1);
            // После снабжения владелец свободен. Пока партия работает, уже возможен
            // вывоз старого остатка. Не записываем ещё не произведённую партию в груз.
            if (calibrated && order=="P2" && output>r.OutputQuantity)
            {
                if (!Sell(output-r.OutputQuantity,true)) return Fail("ExpiredOrPartial");
                time=Math.Max(done,time);
            }
            else time=done;
            if ((!calibrated || order!="P2" || firstArrival==0) && !Sell(output,true)) return Fail("ExpiredOrPartial");
            if (!calendar.Evaluate()) return Fail("Calendar");
            var money=calendar.Balance;
            return new(order,null,time,paid,money.Sales,money.Spending,money.Minimum,start-ready,
                calendar.Stock(l.Output.Id.Value,product),calendar.Stock(l.Input.Id.Value,item),money.Pending,
                early,contested,units,exposure,working,firstArrival) {FirstPaidAt=firstPaid};
        }
    }
}
