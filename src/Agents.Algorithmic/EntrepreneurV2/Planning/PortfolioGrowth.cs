using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

internal sealed record ExpansionTest(string Reason,long Attendance,long Spare,long Displaced,long Net,
    long Competitors,int Unproven,long OwnUse,long OutsideMinor,long CapitalMinor,long CapitalReserve,
    long Travel,long Exposure,long PaidMinor,long CashDeltaMinor);

internal sealed partial class PortfolioMemory
{
    // Время из текущего бюджета обмениваем только на реально заменяемую
    // работу. Непредвиденная остановка и простаивающее поручение не резерв.
    internal ExpansionTest Expansion(Business b,RecipeDefinition recipe,long need,long grossNet,long attended,
        long owner,long horizon,long fixedCost,long reserve,long baseline,long own,long? demand=null,long? revenue=null)
    {
        var time=Budget();
        var recent=Budget(1000);
        string item=recipe.OutputItem;
        long units=recipe.OutputQuantity;
        var active=b.Lines.Where(l=>l.Workshop.Enabled || l.InProcess || l.Paid>0).DistinctBy(x=>x.Id).ToArray();
        // Даже вертикальная интеграция не устраняет незапущенный корпус.
        // Сначала проверяем возможность загрузить уже купленную мощность.
        int weak=0;
        bool duplicate=Stage=="G" && b.Lines.Any(l=>l.Product==item &&
            (History.Find(x=>x.Id==l.Workshop.Id) is not {Samples:>=20} h ||
            h.Running*2<h.Samples || h.Full>0 || l.Held>l.Paid+units));
        if (ReviewCapacity)
            duplicate=CapacityBlocked(b,recipe,demand??need,own);
        long relief=0;
        foreach(var l in active)
        {
            var h=History.Find(x=>x.Id==l.Workshop.Id);
            bool feeds=l.Recipe.Uses(item) && own>0;
            bool removes=recipe.Uses(l.Product) && l.Full;
            bool internalUse=b.Lines.Any(other=>other.Id!=l.Id && other.Recipe.Uses(l.Product) && other.Paid>0);
            if(Stage=="G" && l.Workshop.CompletedBatches==0) {weak++;continue;}
            if (ReviewCapacity && (h is not {Samples:>=20} ||
                l.Paid==0 && !internalUse && h.Completed==0 && l.Held>0)) {weak++;continue;}
            if(!Cooperative && feeds && l.Plant.Delegation!=null && (!ReviewCapacity || InvestmentReview))
                relief+=Math.Min(time.PerPeriod(time.SupplyTravel),b.Memory.Supplies.Where(s=>s.Plant==l.Id && s.Item==item)
                    .Select(s=>s.MeanTicks).DefaultIfEmpty().Max());
            if(!feeds && !removes && (l.Workshop.CompletedBatches==0 ||
                h is {Samples:>=20,Completed:0} && (h.Starved+h.Full+h.Staff)*2>=h.Samples ||
                l.Paid==0 && !internalUse && (l.Held>0 || l.Stalled>b.CrisisTicks) ||
                l.Full && l.Held>l.Paid+units || l.Workshop.Enabled && l.Stalled>2*b.CrisisTicks &&
                l.Recipe.Ingredients.Any(i=>Free(l.Input,i.ItemId)<i.Quantity &&
                  b.O.Equipment.Any(m=>m.Deployed==true && Free(b.Store(m.StorageId),i.ItemId)>=i.Quantity))))
                weak++;
        }
        // Рабочее время для обслуживания, запуска и поездок к покупателям.
        // Подвоз оценён в Estimate с оплатой водителя и машиной в смете.
        long setup=Ceil(owner*1000,horizon);
        long hands=active.Where(l=>l.Plant.Delegation!=null).Sum(l=>l.Workshop.CompletedBatches>0?1:0);
        long personal=Math.Max(1,time.PerPeriod(time.Handling+time.Service+time.Contracts+time.Sales));
        long attention=setup+Math.Min(attended,Math.Max(b.Settings.DecisionIntervalTicks,personal/Math.Max(1,hands)));
        if (ReviewCapacity)
        {
            // Реальный первый пуск оплачивается в ближайшем окне. Нет скидки
            // на чужие автоматизированные линии или будущие поездки.
            // Материалы доставляются частями. Сопоставляем запуск с самым длинным
            // наблюдаемым бюджетом владельца, текущая нагрузка проверяется отдельно.
            setup=Ceil(owner*1000,Math.Min(Budget(5000).Horizon,horizon));
            attention=setup+Math.Min(attended,Math.Max(personal,b.Settings.DecisionIntervalTicks));
        }
        long available=Math.Min(time.PerPeriod(time.Available),recent.PerPeriod(recent.Available));
        // Перераспределяемая часть ручных рейсов остаётся платной. При потере
        // одного направления можно использовать лишь долю заменяемых поездок.
        long freed=Math.Min(time.PerPeriod(time.SupplyTravel),relief);
        long spare=available+freed;
        long rivals=b.Outlook(item).Competitors;
        long outside=0;
        if(own>0)
        {
            // Отказ от закупки экономит доставленную стоимость ровно того
            // объёма, который реально потребляется. Внутренней продажи нет.
            // Ремонт не является ингредиентом рецепта. Не придумываем
            // производственный склад и сэкономленную поездку к нему.
            outside=b.Stable && item=="spare" ? GrowthMemory.SupplyPrice(b,item) :
                Outside(b,item,Math.Min(own,need));
            long covered=Math.Min(own,need);
            if((Cooperative || CapacityReview) && revenue.HasValue)
                grossNet=InternalReturn(grossNet,revenue.Value,need,covered,outside);
            else
            {
                long internalNet=outside*covered-Ceil(Math.Max(0,b.Base(item)*need-grossNet)*covered,need);
                grossNet=grossNet*(need-covered)/Math.Max(1,need)+internalNet;
            }
        }
        long riskNet=CapacityReview ? EntryYield(grossNet,need,own,rivals) :
            grossNet>0 && rivals>0 && own==0 ? grossNet*2/(2+rivals) : grossNet;
        long diverted=Math.Max(0,attention-freed);
        long displaced=InvestmentReview ? b.TimeCost(diverted) : Math.Max(b.TimeCost(diverted),
            Math.Max(baseline,time.PerPeriod(time.CashDeltaMinor))*diverted/1000);
        long alternative=b.Memory.Proposals.Where(p=>p.Horizon>0 && p.Cost>0 && p.Goal!="ExpandEnterprise")
            .Select(p=>Math.Max(0,p.Benefit*(100-p.Risk)/100-p.Cost)*1000/p.Horizon).DefaultIfEmpty().Max();
        long net=riskNet-displaced;
        string why=time.Ticks<Math.Min(1000,horizon) || time.PaidMinor==0 ? "SalesHistory" :
            b.O.OwnDeliveryContracts.Any(c=>c.Supplier==b.O.Participant.Id && c.UnprovidedQuantity>0) ||
            b.O.Fleet is {} f && (!f.OwnRequests.IsEmpty || !f.CatalogWaits.IsDefaultOrEmpty) ? "Commitments" :
            duplicate ? "ExistingCapacity" :
            active.Length==0 || weak>0 ? "RecoverExisting" :
            b.Cash<fixedCost+reserve ? "WorkingReserve" :
            attention>spare ? "OwnerCapacity" :
            net<=0 ? "ContinueBusiness" :
            alternative>=net ? "ExistingInvestment" : "Feasible";
        return new(why,attention,spare,displaced,net,rivals,weak,own,outside,fixedCost,reserve,
            time.Travel,time.Ticks,time.PaidMinor,time.CashDeltaMinor);
    }

    // Прежний дисконт конкуренции V18 относится только к продаваемой
    // доле. Один собственный заказ не защищает от риска весь выпуск.
    internal static long EntryYield(long net,long units,long own,long rivals)
    {
        if(net<=0 || units<=0 || rivals==0) return net;
        long internalUnits=Math.Min(own,units);
        return (long)((Int128)net*(2*units+internalUnits*rivals)/(units*(2+rivals)));
    }

    // Отказ от закупки замещает только соответствующую выручку. Затраты
    // на полные партии, в том числе непроданный хвост, остаются в смете.
    internal static long InternalReturn(long net,long revenue,long need,long covered,long outside) =>
        net-Ceil(revenue*covered,need)+outside*covered;

    private static long Outside(Business b,string item,long count)
    {
        var home=b.Lines.First(x=>x.Recipe.Uses(item)).Input.Position;
        var market=b.O.Retail!;
        var port=b.O.ProductionContent!;
        long price=port.Rules.Imports.FirstOrDefault(x=>x.ItemId==item)?.UnitPriceMinor??b.Base(item);
        long trips=Ceil(count*b.Volume(item),b.Bag.Capacity);
        long Delivered(long unit,Cell at)=>unit+b.TimeCost(2*trips*b.Travel(home,at)+
            2*Handling(b,count*b.Volume(item)))/Math.Max(1,count);
        long best=Delivered(price,port.Terminal);
        if(b.Cooperative)
        {
            long Cost(long n,long unit,Cell at)
            {
                if(n<=0) return 0;
                long volume=n*b.Volume(item);
                long time=2*Ceil(volume,b.Bag.Capacity)*b.Travel(home,at)+2*Handling(b,volume);
                return unit*n+b.TimeCost(time);
            }
            void Partial(long unit,long available,Cell at)
            {
                long q=Math.Min(count,available);
                long total=Cost(q,unit,at)+Cost(count-q,price,port.Terminal);
                best=Math.Min(best,Ceil(total,count));
            }
            foreach(var x in market.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Open && x.Shelf.Item==item && x.CanOrder>0))
                Partial(x.Shelf.Price,x.CanOrder,x.Position);
            foreach(var x in market.Wholesale.Where(x=>x.Order.Seller!=b.Actor && x.Order.Item==item &&
                x.Available>=x.Order.Minimum && x.Order.Minimum<=count && (x.Order.Buyer==0 || x.Order.Buyer==b.Actor)))
                Partial(x.Order.Price,x.Available,x.Order.Position);
            return best;
        }
        foreach(var x in market.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Item==item && x.CanOrder>=count))
            best=Math.Min(best,Delivered(x.Shelf.Price,x.Position));
        foreach(var x in market.Wholesale.Where(x=>x.Order.Seller!=b.Actor && x.Order.Item==item &&
                 x.Available>=count && x.Order.Minimum<=count && (x.Order.Buyer==0 || x.Order.Buyer==b.Actor)))
            best=Math.Min(best,Delivered(x.Order.Price,x.Order.Position));
        return best;
    }
}
