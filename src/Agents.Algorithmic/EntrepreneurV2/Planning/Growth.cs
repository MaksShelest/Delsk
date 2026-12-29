using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Execution;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

// Кассовый прирост к продолжению прежнего дела, отдельно от стоимости запуска.
// Все оценки в сотых монеты, время в тиках. Состояние входит в checkpoint V12.
internal sealed record BusinessCase(long At, long Plant, string Sector, string Kind, string Recipe, string Item,
    int Level, int Version, long Cost, long Reserve, long Owner, long Ready, long Demand, long Batches,
    long Baseline, long Increment, long Horizon, long Payback, long Value, long StartedWith)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Transport {get;init;}
}

internal sealed partial class GrowthMemory
{
    public BusinessCase? Focus { get; set; }
    public long Next { get; set; }
    public long RequestAt { get; set; }
    public int Existing { get; set; }
    public long LastLevel { get; set; }
    public string? Trial { get; set; }
    public long TrialUntil { get; set; }
    public long Commissioned { get; set; }

    internal bool Valid() => TechnologyReview>=0 && (Technology==null ||
        Technology is {Sector:"machinery" or "electronics",Product:"drive" or "prochip",Start:>=0,Capital:>0,
            Reserve:>=0,Cost:>0,Quantity:>0,Price:>0,Profit:>0,Payback:>0,Horizon:>0,Value:>0,
            Plant:>=0,Paid:>=0,Sold:>=0,StageAt:>=0,FirstSale:>=0} && Focus?.Sector==Technology.Sector) && Next>=0 && RequestAt>=0 && TrialUntil>=0 &&
        (Focus==null || Focus is {At:>=0,Level:>=1 and <=5,Version:>=1 and <=3,Cost:>=0,Reserve:>=0,
            Increment:>0,Value:>0,Horizon:>0,Recipe.Length:>0,Item.Length:>0,Sector.Length:>0});

    internal static RecipeDefinition AtLevel(Business b,RecipeDefinition r,int level) =>
        b.O.Economics?.Workshops is {IndustrialPace:>0} w ? r with {FullStaffTicks=w.BatchTicks(r,level)} : r;

    private static int Version(Business b,Line l) =>
        b.O.ProductionContent!.Technologies.FirstOrDefault(x=>x.Workshop==l.Workshop.Id)?.Version??1;

    private static long Import(Business b,string item) =>
        b.O.ProductionContent!.Rules.Imports.FirstOrDefault(x=>x.ItemId==item)?.UnitPriceMinor??b.Base(item);

    internal static long SupplyPrice(Business b,string item)
    {
        long offer=Import(b,item);
        if(b.O.Equipment.Any(m=>m.Deployed==true && m.ResourceItem==item) ||
           b.O.Inventories.Any(i=>Free(i,item)>0) || b.Lines.Any(x=>x.Product==item && x.Workshop.CompletedBatches>0))
            offer=Math.Min(offer,b.Base(item));
        foreach(var s in b.O.Retail!.Offers)
            if(s.Seller!=b.Actor && s.Shelf.Item==item && s.CanOrder>0) offer=Math.Min(offer,s.Shelf.Price);
        foreach(var w in b.O.Retail.Wholesale)
            if(w.Order.Seller!=b.Actor && w.Order.Item==item && w.Available>0) offer=Math.Min(offer,w.Order.Price);
        return offer;
    }

    private readonly record struct Stream(long Demand,long Batches,long UnitMargin,long PeriodNet,long Work,
        long Capital,long Attended,long Active,long Revenue);

    // Потеря времени на новом направлении стоит хотя бы возможного заработка
    // за те же тики. Выбираем большую из альтернатив, не списываем обе.
    internal static long Opportunity(long existingNet, long attended, int lines, long recovery)
    {
        long time=Math.Min(1000,attended+100L*lines+recovery);
        return Math.Max(existingNet*time/1000,LocalTrade.TimeCost(time));
    }

    // Один период прогноза. У открытой заявки один остаток. Повторяемость
    // поставок следует из личных продаж и наблюдаемых волн, а не времени в игре.
    private static Stream Estimate(Business b, Line? l, RecipeDefinition r, ControllerBuildingLevel level, long own,long setup=0)
    {
        var item=r.OutputItem;
        var market=b.Outlook(item);
        long exposure=Math.Max(1,b.Memory.Economy!.Exposure(b.Tick));
        long paid=b.Memory.Paid(item,b.Tick).Units*1000/exposure;
        long windows=Math.Max(1,b.Forecast!.Interval*b.Forecast.Settings.HorizonPeriods);
        long city=Ceil(market.City*market.Confidence*1000,100*windows);
        var history=b.Plan!.Observations.Where(x=>x.Item==item).ToArray();
        long open=history.Select(x=>x.PublicNeed).DefaultIfEmpty().Max();
        long publicDemand=Math.Max(open,market.Spot)+market.Business;
        long repeated=history.Count(x=>x.Bids>0)>=2 ? history.Sum(x=>x.Bids)*4/history.Length : 0;
        bool review=b.Portfolio?.CapacityReview==true;
        long local=Math.Max(publicDemand,city);
        var home=l?.Input.Position??b.Lines[0].Input.Position;
        long leg=review ? b.Travel(home,b.O.ProductionContent!.Terminal) : 0;
        if(review && leg>=1000000) return default;
        long arrival=b.Tick+r.FullStaffTicks+(review ? setup+leg : 0);
        long bids=b.Orders(item).Where(x=>((review ? x.CutoffTick : null)??x.ExpiresAtTick??long.MaxValue)>arrival)
            .Sum(x=>Math.Max(0,x.RemainingQuantity-x.RequestedQuantity));
        long external=Math.Max(bids,repeated)/(1+market.Competitors);
        if(review) local=LocalDemand(b,item,market,history,city,arrival);
        long demand=Math.Max(paid,local+external)+own;
        if (paid==0 && city==0 && repeated==0 && own==0 &&
            (!review || history.Count(w=>w.PublicNeed>0 || w.Components>0)<2))
            demand=Math.Min(demand,r.OutputQuantity);
        if(demand<=0) return default;
        long held=b.O.Inventories.Sum(i=>Free(i,item));
        long price=market.Ceiling>0?Math.Min(market.Ceiling,b.Base(item)*115/100):b.Base(item);
        if((review ? local : city+publicDemand)==0 && external>0)
            price=Math.Min(price,b.Orders(item).Select(x=>x.UnitPriceMinor).DefaultIfEmpty(b.Base(item)).Max());
        if(own>0) price=Math.Min(price,Import(b,item));
        long cost=r.Ingredients.Sum(i=>i.Quantity*SupplyPrice(b,i.ItemId));
        long volume=r.OutputQuantity*b.Volume(item)+r.Ingredients.Sum(i=>i.Quantity*b.Volume(i.ItemId));
        if(!review) leg=b.Travel(home,b.O.ProductionContent!.Terminal);
        if(leg>=1000000) return default;
        long back=review ? b.Travel(b.O.ProductionContent!.Terminal,home) : leg;
        if(back>=1000000) return default;
        long space=b.O.LogisticsRules.CargoCapacity;
        long haul=review ? Ceil(volume*(leg+back),space)+2*Handling(b,volume)
            : 2*(Ceil(volume*leg,space)+Handling(b,volume));
        long labor=Economics.TransportPay(b,b.O.LogisticsRules.WageMinor,1,haul);
        var quote=Economics.Quote(b,r,l?.Group?.WageMinor??level.WageMinor,level.Level,price*r.OutputQuantity,cost,labor,0);
        long hands=(l?.Workshop.Staff??0)+b.O.Unemployed;
        int workers=(int)Math.Min(r.RequiredStaff,Math.Max(r.MinimumStaff,hands));
        long productivity=b.O.Economics!.Workshops!.Productivity(workers,r);
        long processing=Ceil(r.FullStaffTicks*100,Math.Max(1,productivity));
        long ports=l==null?1:Math.Max(1,b.O.OwnLogistics.Count(x=>x.EnterpriseId==l.Plant.Id && x.GroupId.Value>0));
        long bound=Math.Min(1000/processing,1000*ports/Math.Max(1,haul));
        var sample=b.Plan.Activity.FirstOrDefault(x=>x.Id==l?.Workshop.Id);
        if(sample is {Elapsed:>0} && l?.Product==item)
        {
            long achieved=sample.Recent*1000/sample.Elapsed;
            long scale=Math.Max(1,l.Recipe.FullStaffTicks);
            bound=Math.Min(bound,Math.Max(1,(achieved+1)*scale/processing+1));
        }
        // Первый образец до появления собственной статистики ограничен поставкой и спросом.
        long batches=Math.Min(bound,Ceil(Math.Max(0,demand-held),r.OutputQuantity));
        long sold=Math.Min(batches*r.OutputQuantity,Math.Max(0,demand-held));
        long net=quote.Margin*batches-(batches*r.OutputQuantity-sold)*price;
        long owner=l?.Plant.Delegation!=null ? Math.Min(1000,b.Settings.DecisionIntervalTicks*batches) : Math.Min(1000,haul*batches);
        return new(demand,batches,quote.Margin,net,processing,quote.Cost,owner,processing*batches,price*sold);
    }

    internal void Review(Business b)
    {
        if(b.Living is not {Invest:true} rules || b.O.Development is not {} dev ||
            b.O.ProductionContent is not {} port || b.O.Economics?.IndustrialParcels is not {} parcels ||
            b.Lines.Length==0 || b.O.ProvincialProgram is {Status:"Open"}) return;
        var plan=b.Plan!;
        long levels=b.Lines.Sum(l=>l.Plant.Level+Version(b,l));
        bool changed=levels!=LastLevel;
        LastLevel=levels;
        if(dev.Projects.Length!=0 || port.Projects.Length!=0) return;
        if ((b.Balanced || b.Development) && ContinueTechnology(b,rules)) return;
        // После завершения строительства Core устанавливает базовый рецепт.
        // Закрепляем цель за фактически введённым корпусом до пробного выпуска.
        if (changed && b.Portfolio?.Stage=="G" && Focus is {Plant:0} project &&
            b.O.Buildings.Count(x=>x.TypeId==project.Sector)>Existing)
        {
            long id=b.O.Buildings.Where(x=>x.TypeId==project.Sector).Max(x=>x.Id.Value);
            if(b.Lines.Any(l=>l.Id==id))
            {
                Commissioned=b.Tick;
                Focus=project with {At=b.Tick,Kind="Product",Plant=id,Cost=0,Reserve=b.Reserve};
                plan.Sector=null;
                Next=b.Tick+rules.StrategyTicks;
                plan.Note("Commission");
                return;
            }
        }
        // Ввод нового корпуса или оснастки не отменяет причину инвестиции.
        // Подтверждаем, что можно оплатить и сбыть хотя бы пробную партию.
        if (changed && Focus is {Kind:"Expand" or "Modernize"} built &&
            b.Lines.FirstOrDefault(x=>x.Id==built.Plant) is {} commissioned &&
            commissioned.Plant.Level>=built.Level && commissioned.Recipe.Id!=built.Recipe)
        {
            var target=b.O.Map.Recipes.First(r=>r.Id==built.Recipe);
            var view=b.Outlook(built.Item);
            var visible=view.City+view.Business+view.Spot+
                b.Orders(built.Item).Sum(o=>Math.Max(0,o.RemainingQuantity-o.RequestedQuantity));
            var missing=target.Ingredients.Sum(i=>Math.Max(0,i.Quantity-Free(commissioned.Input,i.ItemId))*SupplyPrice(b,i.ItemId));
            if ((visible>0 || b.Memory.Paid(built.Item,b.Tick).Units>0 ||
                plan.Observations.Any(w=>w.Item==built.Item && w.Bids+w.PublicNeed>0)) && b.Cash-b.Reserve>=missing)
            {
                Commissioned=b.Tick;
                Focus=built with {At=b.Tick,Kind=built.Version>Version(b,commissioned)?"Modernize":"Product",
                    Cost=0,Reserve=b.Reserve};
                Next=b.Tick+rules.StrategyTicks;
                plan.Note("Commission");
                return;
            }
        }
        if(b.Portfolio?.Stage=="G" && Focus is {Kind:"Product"} trial && trial.At==Commissioned &&
            b.Tick-Commissioned<4*rules.StrategyTicks && b.Cash>b.Reserve &&
            b.Lines.Any(l=>l.Id==trial.Plant && (l.Recipe.Id!=trial.Recipe || l.Workshop.CompletedBatches==0))) return;
        if(Focus is {Kind:"Product"} batch && batch.At==Commissioned &&
            b.Tick-Commissioned<4*rules.StrategyTicks && b.Memory.Paid(batch.Item,b.Tick).Units==0 &&
            b.O.Inventories.Sum(i=>Free(i,batch.Item))==0 && b.Cash>b.Reserve) return;
        if(!changed && b.Tick<Next) return;
        Next=b.Tick+rules.StrategyTicks;
        if(Focus is {} current && !changed && b.Tick-current.At<5*rules.StrategyTicks &&
           (current.Cost>0 || current.Kind=="Product" && b.Tick-current.At<2*rules.StrategyTicks)) return;
        if(Focus is {Kind:"Product"} prior && b.Memory.Paid(prior.Item,b.Tick).Units==0)
        { Trial=prior.Item; TrialUntil=b.Tick+rules.StrategyTicks*3; }
        Focus=null;
        if(plan.Sector!=null && b.O.Buildings.Count(x=>x.TypeId==plan.Sector)==Existing && b.Tick<plan.InvestAt+rules.StrategyTicks*4) return;
        plan.Sector=null;
        long working=Investment.WorkingCapital(b)+b.Lines.Sum(l=>l.BatchCost+
            l.Recipe.Ingredients.Sum(i=>i.Quantity*SupplyPrice(b,i.ItemId)));
        long horizon=b.O.Economics.EnterpriseSupply?.InvestmentHorizonTicks??24000;
        long funds=b.Cash-working;
        if(funds<=0) {plan.Note("CapitalReserve");return;}
        long Materials(IEnumerable<MaterialCost> parts)=>parts.Sum(m=>m.Quantity*SupplyPrice(b,m.ItemId));
        long best=0;
        long total=0;
        bool specialize=b.Memory.Trade?.Specialize==true;
        long recovery=0;
        if(specialize)
        {
            // До новой стройки придётся возобновить выпуск либо разобрать запас.
            // Связанный проект сам может устранить нехватку материала.
            foreach(var x in b.Lines.DistinctBy(x=>x.Id))
            {
                if(x.Stalled>=b.CrisisTicks || x.Held>=x.Paid+2*x.Recipe.OutputQuantity ||
                    x.Plant.Delegation==null || x.Margin<=0)
                    recovery+=rules.StrategyTicks;
            }
        }
        var catalog=b.O.Map.Recipes.ToDictionary(r=>r.Id);
        var links=port.Rules.Versions.ToDictionary(x=>x.RecipeId);

        void Compare(Line? l,ControllerBuildingType type,ControllerBuildingLevel level,int version,string kind,
            RecipeDefinition r,long capital,long ready,long owner,Stream baseline,long own=0)
        {
            bool add=l==null;
            bool repair=add && b.Stable && r.OutputItem=="spare";
            Stream target;
            if(repair)
            {
                if(plan.Repairs is not {} book || b.Tick<book.NextReview) return;
                book.NextReview=b.Tick+1000;
                var rate=book.Rate(b.Outlook(r.OutputItem).Competitors);
                own=rate.Own;
                long demand=own+rate.External;
                long count=Math.Min(Ceil(demand,r.OutputQuantity),1000/r.FullStaffTicks);
                long price=b.Base(r.OutputItem);
                long input=r.Ingredients.Sum(i=>i.Quantity*SupplyPrice(b,i.ItemId));
                var quote=Economics.Quote(b,r,level.WageMinor,level.Level,price*r.OutputQuantity,input,0,0);
                target=new(demand,count,quote.Margin,quote.Margin*count,r.FullStaffTicks,quote.Cost,0,
                    count*r.FullStaffTicks,Math.Min(demand,count*r.OutputQuantity)*price);
            }
            else target=Estimate(b,l,r,level,own,ready+owner);
            bool review=add && b.Portfolio?.InvestmentReview==true;
            void Reject(string reason)
            {
                plan.Note(reason);
                if(repair || review || add && b.Cooperative) b.Portfolio!.Report?.Invoke(new(b.Tick,b.Actor,"EntryReview","declined",reason,0,
                    r.OutputItem,new {Sector=type.Id,Recipe=r.Id,Capital=capital,Working=working,Funds=funds,
                        Batch=target.Capital,Demand=target.Demand,Batches=target.Batches,Margin=target.UnitMargin,
                        PeriodNet=target.PeriodNet,Ready=ready,Owner=owner,OwnerMinor=b.TimeCost(owner),
                        Horizon=horizon,Staff=r.MinimumStaff,Workers=b.O.Unemployed},true));
                b.Memory.GrowthObserver?.Invoke(new(b.Tick,b.Actor,l?.Id??0,type.Id,kind,r.Id,r.OutputItem,
                    level.Level,capital,target.Demand,target.UnitMargin,reason));
            }
            if (add && b.Balanced)
            {
                var outlook=b.Outlook(r.OutputItem);
                long earliest=b.Tick+ready+owner+r.FullStaffTicks+
                    b.Travel(b.Lines[0].Input.Position,port.Terminal);
                var orders=b.Orders(r.OutputItem).Where(x=>(x.CutoffTick??x.ExpiresAtTick??long.MaxValue)>earliest);
                long confirmed=orders.Sum(x=>Math.Max(0,x.RemainingQuantity-x.RequestedQuantity));
                long privateNeed=b.O.Retail!.Demand.Where(x=>x.Buyer!=b.Actor && x.Item==r.OutputItem &&
                    (x.UntilTick==0 || x.UntilTick>earliest)).Sum(x=>x.Funded);
                // Заказы, истекающие до ввода здания, не финансируют проект.
                // Для экспортной специализации проверяем и повторяемость, и
                // реальную маржу доставки с доступной партии сырья.
                bool repeat=plan.Observations.Count(x=>x.Item==r.OutputItem && x.Bids>0)>=3;
                if (own+privateNeed+confirmed+outlook.City==0 &&
                    (!repeat || outlook.Competitors>0 || !b.Orders(r.OutputItem).Any()))
                {Reject("NoDurableOutlet");return;}
                if (r.Ingredients.Any(i=>!Flow.CanObtain(b,i.ItemId))) {Reject("NoSource");return;}
                long materials=r.Ingredients.Sum(i=>Import(b,i.ItemId)*i.Quantity);
                long bid=b.Orders(r.OutputItem).Select(x=>x.UnitPriceMinor).DefaultIfEmpty().Max();
                long carriage=2*b.Travel(b.Lines[0].Input.Position,port.Terminal);
                long trips=r.Ingredients.Sum(i=>Ceil(i.Quantity*b.Volume(i.ItemId)*target.Batches,b.O.LogisticsRules.CargoCapacity));
                long freight=Economics.TransportPay(b,b.O.LogisticsRules.WageMinor,1,trips*carriage);
                long sale=b.TimeCost(carriage*Ceil(target.Batches*r.OutputQuantity*b.Volume(r.OutputItem),b.Bag.Capacity));
                var quote=Economics.Quote(b,r,level.WageMinor,level.Level,bid*r.OutputQuantity,materials,0,0);
                if (own+privateNeed+outlook.City==0 && (quote.Margin*target.Batches<=freight+sale ||
                    trips*carriage>1000)) {Reject("DeliveryMargin");return;}
            }
            if(target.Demand==0 || target.Batches==0) {Reject("UnconfirmedDemand");return;}
            if(target.UnitMargin<=0) {Reject("NegativeMargin");return;}
            if(funds<capital+target.Capital) {Reject("WorkingCapital");return;}
            if(add && funds-capital<(review ? 0 : working)+3*target.Capital) {Reject("CapitalReserve");return;}
            if(add && !repair && own==0 && b.Outlook(r.OutputItem).City==0 &&
               plan.Observations.Count(x=>x.Item==r.OutputItem && (x.PublicNeed>0 || x.Bids>0 ||
                   b.Portfolio?.CapacityReview==true && x.Components>0))<2)
            {Reject("SingleBid");return;}
            if(add && !b.Lines.Any(x=>x.Plant.Delegation!=null && x.Paid>0 && x.Stalled<b.CrisisTicks)) {Reject("CoreSupply");return;}
            if(add && b.O.Unemployed<r.MinimumStaff) {Reject("Hiring");return;}
            long delay=ready+owner;
            long remaining=Math.Max(0,horizon-delay);
            bool same=l?.Product==r.OutputItem;
            // При смене ассортимента часть окна остаётся у старой линии. При
            // открытии ещё одной площадки меняется и доход основного предприятия.
            long displaced=same?baseline.PeriodNet:baseline.PeriodNet*Math.Min(1000,target.Active+target.Attended)/1000;
            if(add) displaced=total*Math.Min(1000,target.Attended+100*b.Lines.Length)/1000;
            // У отдельного ремонтного производства занятость определится
            // ниже при сравнении реальных способов перевозки.
            if(add && specialize && !repair)
            {
                displaced=Opportunity(total,target.Attended,b.Lines.Length,kind=="Vertical" ? 0 : recovery);
                if(target.PeriodNet<=displaced) {Reject("OwnerTime");return;}
            }
            string? transport=null;
            long increment=target.PeriodNet-displaced;
            if(add && b.Portfolio is {} portfolio)
            {
                var test=portfolio.Expansion(b,r,Math.Min(target.Demand,target.Batches*r.OutputQuantity),
                    target.PeriodNet,target.Attended,owner,horizon,capital,working+target.Capital,total,own,target.Demand,target.Revenue);
                portfolio.Report?.Invoke(new(b.Tick,b.Actor,kind,test.Reason=="Feasible"?"candidate":"declined",
                    test.Reason,0,r.OutputItem,test,true));
                if(b.Stable && (repair || test.Reason=="OwnerCapacity" || b.Development && test.Reason=="Feasible" && b.Lines.Length>1) &&
                    test.Reason is "Feasible" or "OwnerCapacity" or "ContinueBusiness")
                {
                    var route=Organise(b,r,level,target,capital,working,owner,horizon,own,test.Spare);
                    if(route==null) {Reject("NoOperatingPlan");return;}
                    transport=route.Mode;
                    increment=portfolio.CapacityReview ? PortfolioMemory.EntryYield(route.Net,
                        Math.Min(target.Demand,target.Batches*r.OutputQuantity),own,test.Competitors) : route.Net;
                    capital=route.Capital;
                    delay=ready+route.Setup;
                    remaining=Math.Max(0,horizon-delay);
                    target=target with {Capital=route.Working-working,Attended=route.Owner};
                    if (b.Memory.Proposals.Any(p=>p.Horizon>0 && p.Cost>0 &&
                        (p.Benefit*(100-p.Risk)/100-p.Cost)*1000/p.Horizon>=increment))
                    {Reject("ExistingInvestment");return;}
                }
                else
                {
                    if(test.Reason!="Feasible") {Reject(test.Reason);return;}
                    increment=test.Net;
                }
            }
            if(same && capital>0 && b.Portfolio is {CapacityReview:true} observed)
            {
                var history=observed.History.Find(x=>x.Id==l!.Workshop.Id);
                var signals=plan.Observations.Where(x=>x.Item==r.OutputItem).ToArray();
                long before=increment;
                increment=RealizableGain(increment,target.PeriodNet,baseline.Batches*l!.Recipe.OutputQuantity,
                    target.Batches*r.OutputQuantity,history,signals.Sum(x=>x.Short),signals.Sum(x=>x.Samples));
                observed.Report?.Invoke(new(b.Tick,b.Actor,"InvestmentYield",increment>0?"candidate":"declined",
                    increment<before?"LimitedThroughput":"UnitMargin",l.Id,r.OutputItem,
                    new {Before=before,After=increment,Target=target.Batches,Current=baseline.Batches,
                        target.Demand,History=history?.Reading(),Cost=capital,Owner=owner},true));
            }
            if(increment<=0) {Reject("ContinueCurrent");return;}
            int uncertainty=add ? 55 : b.Memory.Paid(r.OutputItem,b.Tick).Units>0 ? 10 : 30;
            long adjusted=increment*(100-uncertainty)/100;
            // Для нового объекта Expansion уже включил присутствие владельца в поток.
            long cost=capital+(transport!=null ? b.HaulTime(owner) : review?0:b.TimeCost(owner))+Math.Max(0,baseline.PeriodNet)*ready/1000;
            long gain=adjusted*remaining/1000-cost;
            if(adjusted<=0 || gain<=0) {Reject("Payback");return;}
            long payback=delay+Ceil(cost*1000,adjusted);
            // Устойчивое продолжение старого выпуска служит нулевой альтернативой.
            long score=gain/(1+payback/1000);
            if(kind=="Product")
            {
                if(l!.Paid>0 && baseline.PeriodNet>0 && target.PeriodNet*1000<=baseline.PeriodNet*(target.Active+target.Attended)*5/4)
                {Reject("ContinueCurrent");return;}
                score=Math.Min(score,Math.Max(1,target.UnitMargin*target.Batches));
            }
            if(score<=best) return;
            best=score;
            Focus=new(b.Tick,l?.Id??0,type.Id,kind,r.Id,r.OutputItem,level.Level,version,capital,
                working+target.Capital,owner,delay,target.Demand,target.Batches,add?total:baseline.PeriodNet,
                increment,horizon,payback,gain,b.Cash){Transport=transport};
        }

        foreach(var l in b.Lines.DistinctBy(x=>x.Id))
        {
            var building=b.O.Buildings.Single(x=>x.Id.Value==l.Id);
            var type=b.O.BuildingTypes.Single(x=>x.Id==building.TypeId);
            var active=type.Levels[building.Level-1];
            var baseline=Estimate(b,l,l.Recipe,active,0);
            total+=Math.Max(0,baseline.PeriodNet);
            long xp=dev.Experience.First(x=>x.Industry==type.Id).Total;
            int installed=Version(b,l);
            foreach(var level in type.Levels.Where(x=>x.Level>=active.Level && x.Level<=active.Level+1))
            {
                bool expand=level.Level>active.Level;
                if(expand && !dev.Rules.CanConstructLevel(type.Id,level.Level,xp)) {plan.Note("Experience");continue;}
                foreach(string id in level.UnlockedRecipes)
                {
                    var v=links[id];
                    bool upgrade=v.Version>installed;
                    if(v.TechnologyLevel>DevelopmentRules.Technology(xp) || v.Version>installed+1) continue;
                    if(!expand && !upgrade && id==l.Recipe.Id) continue;
                    var r=AtLevel(b,catalog[id],level.Level);
                    if(!expand && !upgrade && Trial==r.OutputItem && TrialUntil>b.Tick)continue;
                    var tool=upgrade?port.Rules.Modernizations.First(x=>x.Version==v.Version):null;
                    long capital=(expand ? level.PriceMinor+Materials(level.Materials) : 0)+
                        (tool==null ? 0 : tool.PriceMinor+Materials(tool.Materials));
                    long ready=(expand ? level.ConstructionTicks:0)+(tool?.Ticks??0);
                    long owner=capital==0?b.Settings.DecisionIntervalTicks:
                        2*b.Travel(l.Input.Position,port.Terminal)*(expand ? level.Materials.Length:tool!.Materials.Length);
                    if(capital>0 && b.Portfolio?.CapacityReview==true)
                    {
                        IEnumerable<MaterialCost> parts=expand?level.Materials:[];
                        if (tool!=null) parts=parts.Concat(tool.Materials);
                        owner=SetupTravel(b,l,parts);
                    }
                    Compare(l,type,level,v.Version,expand?"Expand":upgrade?"Modernize":"Product",r,
                        capital,ready,owner,baseline);
                }
            }
        }
        if(b.Settings.ExpansionWeight>0 && b.Lines.Any(l=>l.Paid>0 && l.Plant.Delegation!=null))
        foreach(var type in b.O.BuildingTypes.Where(t=>t.Kind==BuildingKind.Production))
        {
            var level=type.Levels[0];
            long capital=level.PriceMinor+parcels.ParcelCost()+Materials(level.Materials)+b.O.LogisticsRules.PurchasePriceMinor;
            if(capital>=funds && b.Portfolio?.InvestmentReview!=true && !(b.Stable && type.Id=="machinery")) continue;
            foreach(string id in level.UnlockedRecipes.Where(id=>links[id].TechnologyLevel==1))
            {
                var r=catalog[id];
                bool upstream=b.Lines.Any(l=>l.Recipe.Uses(r.OutputItem));
                bool linked=upstream || b.Lines.Any(l=>r.Uses(l.Product));
                if(b.Portfolio?.ReviewCapacity!=true && !linked && b.O.Buildings.Any(x=>x.TypeId==type.Id)) continue;
                if(specialize && !linked && b.Lines.Any(x=>x.Plant.Delegation==null ||
                    x.Workshop.CompletedBatches==0 || x.Paid==0 && !b.Lines.Any(y=>y.Id!=x.Id && y.Recipe.Uses(x.Product))))
                {plan.Note("UnprovenPortfolio");continue;}
                long own=b.Lines.Sum(l=>l.Recipe.Ingredients.Where(i=>i.ItemId==r.OutputItem)
                    .Sum(i=>i.Quantity*l.Paid/l.Recipe.OutputQuantity));
                if(b.Portfolio!=null && own>0)
                    own=own*1000/Math.Max(1,b.Memory.Economy!.Exposure(b.Tick));
                long runs=level.Materials.Length;
                long loading=0;
                if (b.Portfolio?.ReviewCapacity==true)
                {
                    long volume=level.Materials.Sum(m=>m.Quantity*b.Volume(m.ItemId));
                    runs=Math.Max(1,Ceil(volume,b.Bag.Capacity));
                    loading=2*Handling(b,volume);
                }
                Compare(null,type,level,1,linked?"Vertical":"Diversify",r,capital,level.ConstructionTicks,
                    loading+2*runs*b.Travel(b.Lines[0].Input.Position,port.Terminal),default,own);
            }
        }
        if (b.Stable && Focus is {Plant:0} entry)
            b.Portfolio!.Report?.Invoke(new(b.Tick,b.Actor,"EntryReview","selected",entry.Transport??entry.Kind,
                0,entry.Item,entry,true));
        if ((b.Balanced || b.Development) && b.Settings.ExpansionWeight>0)
            CompareTechnology(b,working,horizon,best);
        if(Focus is not {} chosen) {plan.Note("Continue");return;}
        b.Memory.GrowthObserver?.Invoke(new(b.Tick,b.Actor,chosen.Plant,chosen.Sector,chosen.Kind,chosen.Recipe,
            chosen.Item,chosen.Level,chosen.Cost,chosen.Demand,0,"Focus",chosen));
        plan.Note("Plan"+chosen.Kind);
        if(chosen.Plant==0)
        {
            Existing=b.O.Buildings.Count(x=>x.TypeId==chosen.Sector);
            plan.Sector=chosen.Sector;
            plan.FixedCost=chosen.Cost;
            plan.ProjectValue=chosen.Value;
            plan.InvestAt=b.Tick+rules.StrategyTicks;
        }
    }

    // Вариант опыта оборачиваемости. Заказы, оплаченный темп и пробная партия
    // учитываются раздельно. Снижение порога возобновления предотвращает частые переключения.
    internal static bool Surplus(Business b, Line l)
    {
        if(b.Industry==null || (!b.Development && b.Memory.Trade?.LimitSurplus!=true && !(b.Cooperative && Series.Pressure(b,l))) ||
           b.Plan?.Component==l.Product || b.Development && b.Industry.PracticeBatches(b,l)>0 ||
           b.Preparing(l) || b.O.ProvincialProgram is {Status:"Open"}) return false;
        long batch=l.Recipe.OutputQuantity;
        if(l.Held<batch*2) return false;
        long paid=Ceil(l.Paid*2*b.Living!.StrategyTicks,Math.Max(1,b.Memory.Economy!.Exposure(b.Tick)));
        long capital=b.Orders(l.Product).Sum(x=>Math.Max(0,x.RemainingQuantity-x.RequestedQuantity));
        long local=b.O.Retail!.Demand.Where(d=>d.Buyer!=b.Actor && d.Item==l.Product).Sum(d=>d.Funded)
            +b.O.Retail.InstitutionalOrders.Where(x=>x.Status=="Open" && x.Deadline>b.Tick && x.Item==l.Product).Sum(x=>x.Remaining);
        long own=b.Lines.Where(x=>x.Workshop.Enabled && x.Recipe.Uses(l.Product)).Sum(x=>
            x.Recipe.Ingredients.Single(i=>i.ItemId==l.Product).Quantity*3);
        long target=Math.Max(paid,local+capital)+own;
        if (b.Development)
        {
            // Сохраняем запас до следующего планового посещения и одну отправку.
            long load=b.O.LogisticsRules.CargoCapacity/b.Volume(l.Product);
            target=Math.Max(target,Math.Max(load,l.Paid)+own);
        }
        if((b.Cooperative || b.Development) && b.O.OwnDeliveryContracts.Any(d=>d.Supplier.Value==b.Actor && d.ClosedTick==null &&
            d.ItemId==l.Product && d.UnprovidedQuantity>l.Held)) return false;
        return l.Held>=target+(l.Workshop.Enabled ? 4 : 2)*batch;
    }

    internal static bool Pausing(Business b,Line l) =>
        b.Industry?.Focus is {} p && p.Plant==l.Id &&
        (p.Level>l.Plant.Level || p.Version>Version(b,l) && !l.InProcess);

    internal void Execute(Business b,Options options)
    {
        if(Focus is not {} p || p.Plant==0 || b.O.Development is not {Projects.Length:0} dev ||
           b.O.ProductionContent is not {Projects.Length:0} port ||
           b.Plan!.Component!=null && !(b.Development && Technology?.Plant==p.Plant && b.Plan.Component==p.Item)) return;
        var l=b.Lines.FirstOrDefault(x=>x.Id==p.Plant);
        if(l==null) return;
        var type=b.O.BuildingTypes.First(t=>t.Id==p.Sector);
        var level=type.Levels[p.Level-1];
        var r=b.O.Map.Recipes.First(x=>x.Id==p.Recipe);
        var here=b.O.Participant.Position;
        bool expand=p.Level>l.Plant.Level;
        bool modern=p.Version>Version(b,l);
        long value=Math.Max(1,Math.Max(p.Increment,p.Value*1000/p.Horizon));
        if(expand || modern)
        {
            var tool=modern?port.Rules.Modernizations.First(m=>m.Version==p.Version):null;
            long price=expand?level.PriceMinor:tool!.PriceMinor;
            if(b.Cash<Math.Max(Investment.WorkingCapital(b),p.Reserve)+price) {b.Plan.Note("ReserveAtExecution");return;}
            IEnumerable<MaterialCost> parts=expand?level.Materials:tool!.Materials;
            foreach(var x in parts)
            {
                long have=Free(l.Input,x.ItemId);
                if(have>=x.Quantity) continue;
                Supply.Source(b,options,l,l.Input,x.ItemId,x.Quantity-have,expand?"ExpansionMaterials":"WorkshopMaterials",
                    value+price,true,have);
                return;
            }
            if(expand && !dev.Preparing.Contains(l.Id) && l.Plant.Workshops.Any(w=>w.Enabled || w.BatchId!=0))
            {
                options.Add(l,"PrepareGrowth","FinishBatch",p.Item,1,0,value,0,1,0,
                    [new(ActionKind.PrepareEnterpriseExpansion,Building:new(l.Id))]);
                return;
            }
            if(l.InProcess || expand && l.Plant.Workshops.Any(w=>w.Enabled || w.BatchId!=0))return;
            if(!expand && l.Workshop.Enabled)
            {
                options.Add(l,"PrepareGrowth","StopToModernize",p.Item,1,0,value,0,1,0,
                    [new(ActionKind.SetProductionEnabled,Enterprise:l.Plant.Id,WorkshopId:l.Workshop.Id,Enabled:false)]);
                return;
            }
            var action=expand ? new GameAction(ActionKind.UpgradeBuilding,Building:new(l.Id),Quantity:p.Level) :
                new GameAction(ActionKind.ModernizeWorkshop,Enterprise:l.Plant.Id,WorkshopId:l.Workshop.Id,Quantity:p.Version);
            options.Add(l,expand?"ExpandEnterprise":"ModernizeWorkshop",p.Kind,p.Item,1,b.Cash,p.Value+price,
                price,b.Travel(here,l.Input.Position)+1,0,At(here,l.Input.Position,action));
            return;
        }
        // Смена рецепта уже исполнена, но первая партия могла не стартовать.
        // Учитываем только подтверждённый Core недокомплект этого цеха.
        var wear=l.Recipe.Id==r.Id && l.Service is {WearInputs.IsDefaultOrEmpty:false} state
            ? state.WearInputs.FirstOrDefault(x=>x.Workshop==l.Workshop.Id && x.Recipe==r.Id)?.Required : null;
        bool training=Technology?.Plant==l.Id;
        if(l.Recipe.Id==r.Id && wear==null && !training) return;
        if(training && l.Recipe.Id==r.Id && PracticeBatches(b,l)==0) return;
        if(b.Preparing(l) || b.Room(l.Output,r.OutputItem)<r.OutputQuantity) return;
        if(l.InProcess) return;
        long remaining=training ? Math.Max(1,PracticeBatches(b,l)) : 1;
        var missing=wear ?? r.Ingredients.FirstOrDefault(x=>Free(l.Input,x.ItemId)<x.Quantity*remaining);
        if(missing!=null)
        {
            long have=Free(l.Input,missing.ItemId);
            long count=missing.Quantity*(wear==null ? remaining : 1)-have;
            if(count<=0)return;
            long owned=b.O.Inventories.Sum(i=>Free(i,missing.ItemId));
            var market=b.O.Retail!;
            long ask=Import(b,missing.ItemId);
            if(owned==have && b.Tick>=RequestAt && b.Cash-b.Reserve>ask*count &&
               !market.Demand.Any(x=>x.Buyer==b.Actor && (x.UntilTick>0 || x.Item==missing.ItemId)) &&
               !market.Offers.Any(x=>x.Shelf.Item==missing.ItemId && x.CanOrder>0))
            {
                RequestAt=b.Tick+b.Living!.ReviewTicks*4;
                options.Add(l,"PublishNeed","FundedTrial",missing.ItemId,count,owned,value,0,1,0,
                    [new(ActionKind.PublishNeed,ItemId:missing.ItemId,Quantity:owned+count,MaximumPriceMinor:ask,
                        WageMinor:b.Reserve,NeedUntilTick:b.Tick+b.Living.ReviewTicks*2)]);
            }
            Supply.Source(b,options,l,l.Input,missing.ItemId,count,wear==null?"TrialMaterial":"WearMaterial",value+count*ask,true,have);
            return;
        }
        if (training && l.Recipe.Id==r.Id && l.Workshop.Enabled) return;
        List<GameAction> steps=[];
        if(l.Workshop.Enabled) steps.Add(new(ActionKind.SetProductionEnabled,Enterprise:l.Plant.Id,WorkshopId:l.Workshop.Id,Enabled:false));
        if (r.Id!=l.Recipe.Id) steps.Add(new(ActionKind.SetRecipe,Enterprise:l.Plant.Id,WorkshopId:l.Workshop.Id,RecipeId:r.Id));
        steps.Add(new(ActionKind.SetProductionEnabled,Enterprise:l.Plant.Id,WorkshopId:l.Workshop.Id,Enabled:true));
        options.Add(l,"SelectRecipe","Trial",r.OutputItem,r.OutputQuantity,p.Demand,value,0,steps.Count,0,[..steps]);
    }
}
