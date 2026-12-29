using System.Text.Json.Serialization;
using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

// Один проект на пересмотр. Фактический приток отделён от расчётной
// себестоимости. Реальные проводки принадлежат Core.
internal sealed record TechnologyPlan(string Sector, string Product, long Start, long Capital, long Reserve,
    long Price, long Quantity, long Cost, long Ready, long Attendance, long Profit, long Payback,
    long Horizon, long Value, long Plant=0, long StageAt=0, long Paid=0, long Sold=0, long FirstSale=0);

internal sealed partial class GrowthMemory
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public TechnologyPlan? Technology {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long TechnologyReview {get;set;}

    internal void Revenue(string item,long units,long money,long tick)
    {
        if (Technology is {} t && t.Plant!=0 && item==t.Product)
            Technology=t with { Paid=t.Paid+money,Sold=t.Sold+units,FirstSale=t.FirstSale==0?tick:t.FirstSale };
    }

    private static string Stage(string sector,int level) => (sector,level) switch
    {
        ("machinery",1)=>"assemble_motor", ("machinery",2)=>"assemble_conveyor",
        ("machinery",_)=>"assemble_drive", (_,1)=>"make_chip", (_,2)=>"make_board", _=>"make_prochip"
    };

    internal static PlotView? TrialSite(Business b,ControllerBuildingType type)
    {
        // SetStage начинает с одной партии первого рецепта. Rank рассматривает
        // пять таких партий. Пробный выбор не фиксирует участок в памяти.
        var first=b.O.Map.Recipes.First(r=>r.Id==Stage(type.Id,1));
        var o=b.O;
        var dev=o.Development!;
        var footprint=type.Levels.MaxBy(l=>l.Level)!.Footprint;
        var plots=o.Plots.ToDictionary(p=>p.Position);
        bool FreeLand(PlotView p)=>p.BuildingId is null && p.ExpansionFor is null &&
            !p.IsCorridor && !p.IsShopSite && p.ShopParticipantId is null &&
            (p.OwnerId==null || p.OwnerId==o.Participant.Id) &&
            (p.ReservedBy==null || p.ReservedBy==o.Participant.Id);
        bool Fits(PlotView p)
        {
            int index=dev.BuildAnchors.IndexOf(p.Position);
            if (index<0 && !dev.BuildAnchors.IsEmpty) return false;
            var facing=!dev.BuildFacing.IsDefaultOrEmpty && index>=0 && index<dev.BuildFacing.Length
                ? dev.BuildFacing[index] : default;
            return footprint.IsDefaultOrEmpty || footprint.All(c=>plots.TryGetValue(
                IndustrialParcels.Place(p.Position,facing.X,facing.Z,c.X,c.Z),out var cell) && FreeLand(cell));
        }
        // Это смета, не резервирование земли. Перед покупкой контроллер
        // повторно подбирает площадку, а Core проверяет доступность контура.
        var sites=o.Plots.Where(p=>FreeLand(p) && Fits(p)).ToArray();
        return new PortfolioMemory().Rank(b,type,first,sites,0,5).FirstOrDefault();
    }

    // Смета двух доступных путей до заказной продукции уровня III.
    // Компоненты из учебной серии списываются в последующем рецепте.
    private void CompareTechnology(Business b,long working,long horizon,long alternative)
    {
        if (b.Tick<TechnologyReview || b.O.Development is not {} dev ||
            b.O.Economics?.Industry?.City?.Policy?.Exchange is not {} market) return;
        TechnologyReview=b.Tick+market.Period;
        var budget=b.Portfolio!.Budget();
        var plan=b.Plan!;
        var port=b.O.ProductionContent!;
        var living=b.Living!;
        if (budget.Ticks<market.Period || budget.PaidMinor<=0 || budget.CashDeltaMinor<=0 ||
            !b.Lines.Any(x=>x.Paid>0 && x.Plant.Delegation?.Policy is {Paused:false})) return;
        TechnologyPlan? selected=null;
        foreach (var sector in new[]{"machinery","electronics"})
        {
            if (b.O.Buildings.Any(x=>x.TypeId==sector)) continue;
            var type=b.O.BuildingTypes.Single(t=>t.Id==sector);
            var rules=dev.Rules.Industries.Single(i=>i.Id==sector);
            if (rules.PracticeThroughLevel<3) continue;
            var recipe=b.O.Map.Recipes.Single(r=>r.Id==Stage(sector,3));
            string item=recipe.OutputItem;
            if (market.Parts.FirstOrDefault(x=>x.Item==item) is not {} part) continue;
            var history=plan.Observations.Where(x=>x.Item==item && x.Bids>0).ToArray();
            // Даже у известного расписания нет гарантированного покупателя.
            long seen=history.Select(x=>x.Bids).DefaultIfEmpty().Max();
            // Участие в комплекте удерживает бюджет и может вытеснить
            // одиночную заявку из короткого окна. При наблюдаемом партнёре
            // оцениваем одну единицу без премии за успешное завершение.
            bool partner=b.Development && plan.Rivals?.Any(r=>r.Item!=item && r.Until>b.Tick)==true;
            long lots=Math.Min(part.Quantity,Math.Max(seen,partner ? 1 : 0));
            long price=item=="drive"?living.DriveMinor:living.ProchipMinor;
            List<TechnologyTrip>? trips=b.Portfolio.CapacityReview ? [] : null;
            long leg=trips==null ? b.Travel(b.Lines[0].Input.Position,port.Terminal) : 0;
            if (leg>=1000000) continue;
            long capital=b.O.Economics.IndustrialParcels!.ParcelCost()+b.O.LogisticsRules.PurchasePriceMinor;
            long work=0,owner=0,operating=0,travel=0,labour=0,wait=0;
            var inventory=new Dictionary<string,long>();
            var suppliers=new Dictionary<string,long>();
            var reserved=new Dictionary<string,long>();
            Dictionary<(long,string),long>? localUse=trips==null ? null : [];
            bool covered=true;
            void Buy(IEnumerable<MaterialCost> parts,long n,bool launch)
            {
                foreach (var m in parts)
                {
                    long q=n*m.Quantity;
                    long used=Math.Min(q,inventory.GetValueOrDefault(m.ItemId));
                    inventory[m.ItemId]=inventory.GetValueOrDefault(m.ItemId)-used;
                    q-=used;
                    if (q<=0) continue;
                    var offer=port.Imports.FirstOrDefault(x=>x.ItemId==m.ItemId);
                    long unit=Import(b,m.ItemId);
                    long available=(offer?.Remaining??0)-reserved.GetValueOrDefault(m.ItemId);
                    var local=b.O.Retail!.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Item==m.ItemId && x.CanOrder>=q &&
                        (localUse==null || x.Shelf.Open && x.CanOrder-localUse.GetValueOrDefault((x.Shelf.Shop,m.ItemId))>=q))
                        .MinBy(x=>x.Shelf.Price);
                    if (local!=null && (local.Shelf.Price<unit || available<q))
                    {
                        unit=local.Shelf.Price;
                        available=local.CanOrder;
                        suppliers[m.ItemId]=local.Seller;
                        if(localUse!=null)
                        {
                            var key=(local.Shelf.Shop,m.ItemId);
                            localUse[key]=localUse.GetValueOrDefault(key)+q;
                        }
                    }
                    else
                    {
                        suppliers[m.ItemId]=0;
                        reserved[m.ItemId]=reserved.GetValueOrDefault(m.ItemId)+q;
                        // Известно расписание, но будущая партия ещё не куплена.
                        if (available<q && offer!=null && port.Rules.Imports.FirstOrDefault(x=>x.ItemId==m.ItemId)
                                is {Package:>0} schedule)
                        {
                            long refresh=Math.Max(0,offer.NextRefreshTick-b.Tick)+
                                (Ceil(q-available,schedule.Package)-1)*schedule.RefreshTicks;
                            wait=Math.Max(wait,refresh);
                            available=q;
                        }
                    }
                    long space=b.Bag.Capacity/b.Volume(m.ItemId);
                    if (available<q || space==0) covered=false;
                    long loads=Ceil(q,space);
                    trips?.Add(new(m.ItemId,suppliers[m.ItemId]==0 ? port.Terminal : local!.Position,loads,launch));
                    long t=2*loads*leg+2*Handling(b,q*b.Volume(m.ItemId));
                    if (launch) {capital+=q*unit; owner+=t;}
                    else {operating+=q*unit; travel+=t;}
                }
            }
            long xp=dev.Experience.First(x=>x.Industry==sector).Total;
            for (int level=1;level<=3;level++)
            {
                var stage=type.Levels[level-1];
                var r=AtLevel(b,b.O.Map.Recipes.First(x=>x.Id==Stage(sector,level)),level);
                capital+=stage.PriceMinor;
                work+=stage.ConstructionTicks;
                Buy(stage.Materials,1,true);
                labour=Math.Max(labour,r.RequiredStaff);
                long n=lots;
                if(level<3)
                {
                    var p=rules.Products.First(x=>x.RecipeId==r.Id);
                    long need=dev.Rules.ExpansionThreshold(sector,level+1);
                    n=Ceil(need-xp,p.XpPerUnit*r.OutputQuantity);
                    xp=Math.Max(xp,need);
                }
                Buy(r.Ingredients,n,level<3);
                var estimate=Economics.Quote(b,r,stage.WageMinor,level,0,0,0,0);
                if (level<3)
                {
                    capital+=n*estimate.Cost;
                    inventory[r.OutputItem]=r.OutputQuantity*n;
                    work+=r.FullStaffTicks*n;
                }
                else
                {
                    operating+=n*estimate.Cost;
                    work+=n*r.FullStaffTicks;
                    long loads=Ceil(n,b.Bag.Capacity/b.Volume(item));
                    if (trips!=null && b.Bag.Capacity<b.Volume(item)) covered=false;
                    trips?.Add(new(item,port.Terminal,loads,false));
                    travel+=2*loads*leg+2*Handling(b,n*b.Volume(item));
                }
            }
            long gross=price*lots;
            long reserve=working+operating;
            long tax=Economics.Tax(b,gross);
            long rival=1+Math.Max(b.Outlook(item).Competitors,
                b.Development ? plan.Rivals?.Count(r=>r.Item==item && r.Until>b.Tick)??0 : 0);
            PlotView? site=null;
            string? siteProblem=null;
            // До поиска участка отсеиваем случаи, когда даже бесплатный мгновенный подвоз
            // не даст окупаемости, а также заведомую нехватку средств, товаров или работников.
            if (trips!=null && lots>0 && covered && b.Cash>=capital+reserve && b.O.Unemployed>=labour &&
                (gross-tax-operating)*45/100/rival*Math.Max(0,horizon-work-owner-travel-market.Period-wait)/market.Period>capital)
            {
                site=TrialSite(b,type);
                if (site==null) siteProblem="SiteUnavailable";
                else if (TechnologyTrip.Times(site.Position,trips,b.Travel) is {} times)
                {
                    owner+=times.Setup;
                    travel+=times.Recurring;
                    if (b.O.Fleet?.Vehicles.FirstOrDefault(v=>v.Vehicle.Driver==b.Actor) is {} car)
                    {
                        foreach (var route in trips)
                        {
                            var there=Freight.Quote(b,site.Position,route.Destination,car.Model,car.Vehicle.Id);
                            var back=Freight.Quote(b,route.Destination,site.Position,car.Model,car.Vehicle.Id);
                            if (there==null || back==null) {siteProblem="FundsOrAccess";break;}
                            long toll=route.Loads*(there.RoadMinor+there.WearMinor+back.RoadMinor+back.WearMinor);
                            if (route.Launch) capital+=toll;
                            else operating+=toll;
                        }
                        reserve=working+operating;
                    }
                }
                else siteProblem="FundsOrAccess";
            }
            long free=budget.PerPeriod(budget.Available);
            // Поручения и обслуживание не вытесняем. Поездку для свободной продажи
            // можно заменить более выгодным заказом с потерей её вклада.
            long flexible=b.Development ? budget.PerPeriod(budget.Harvest+budget.SupplyTravel+budget.Sales) : 0;
            long timePrice=b.Development ? b.HaulTime(travel) : b.TimeCost(travel);
            long displaced=Math.Max(timePrice,budget.PerPeriod(budget.CashDeltaMinor)*travel/1000);
            long recurring=gross-tax-operating-displaced;
            long profit=recurring*45/100/rival;
            long ready=work+owner+travel+market.Period+wait;
            long cost=capital+(b.Development ? b.HaulTime(owner) : b.TimeCost(owner));
            long payback=profit>0?ready+Ceil(cost*market.Period,profit):long.MaxValue;
            long value=profit*Math.Max(0,horizon-ready)/market.Period-cost;
            long score=value/(1+payback/1000);
            string reason=lots<=0?"NoComponentBid":!covered?"Inputs":b.Cash<capital+reserve?"CapitalReserve":
                b.O.Unemployed<labour?"Hiring":siteProblem!=null?siteProblem:free+flexible<travel+Ceil(owner*1000,horizon)?"OwnerCapacity":
                b.Lines.Any(x=>x.Workshop.Enabled && x.Paid==0 && x.Stalled>b.CrisisTicks)?"RecoverExisting":
                payback>=horizon || value<=0?"Payback":score<=alternative?"ExistingInvestment":"Feasible";
            var candidate=new TechnologyPlan(sector,item,b.Tick,capital,reserve,price,lots,operating,ready,
                owner,profit,payback,horizon,value,StageAt:b.Tick);
            if (b.Portfolio.Report is {} report)
            {
                object detail=trips==null
                    ? new {candidate,suppliers,labour,travel,wait,free,seen,tax,displaced,rival,KitPrice=part.Price,
                        KitUnits=part.Quantity,Standalone=gross,CapitalAvailable=b.Cash}
                    : new {candidate,suppliers,labour,travel,wait,free,seen,tax,displaced,rival,KitPrice=part.Price,
                        KitUnits=part.Quantity,Standalone=gross,CapitalAvailable=b.Cash,Site=site?.Id.Value,
                        Anchor=site?.Position,Quoted=site!=null && siteProblem==null,Trips=trips};
                report(new(b.Tick,b.Actor,"TechnologyReview",reason=="Feasible"?"candidate":"declined",
                    reason,0,item,detail,true));
            }
            if (reason!="Feasible") continue;
            selected=candidate;
            alternative=score;
        }
        if (selected is not {} project) return;
        Technology=project;
        SetStage(b,project,0,1,"Diversify",project.Capital);
    }

    private void SetStage(Business b,TechnologyPlan p,long plant,int level,string kind,long cost)
    {
        string id=Stage(p.Sector,level);
        var r=b.O.Map.Recipes.First(x=>x.Id==id);
        Focus=new(b.Tick,plant,p.Sector,kind,id,r.OutputItem,level,1,cost,p.Reserve,p.Attendance,p.Ready,
            p.Quantity,p.Quantity,0,p.Profit,p.Horizon,p.Payback,p.Value,b.Cash);
        Technology=p with {Plant=plant,StageAt=b.Tick};
        b.Portfolio!.Report?.Invoke(new(b.Tick,b.Actor,"Technology","selected",kind,plant,r.OutputItem,
            new {Project=Technology,Level=level,Recipe=id},true));
    }

    private bool ContinueTechnology(Business b,LivingRules rules)
    {
        if (Technology is not {} p) return false;
        var plan=b.Plan!;
        var type=b.O.BuildingTypes.Single(t=>t.Id==p.Sector);
        var building=b.O.Buildings.FirstOrDefault(x=>x.TypeId==p.Sector && (p.Plant==0 || p.Plant==x.Id.Value));
        long age=b.Tick-p.Start;
        long estimate=p.Paid-Economics.Tax(b,p.Paid)-p.Sold*p.Cost/Math.Max(1,p.Quantity);
        string? end=estimate>=p.Capital?"EstimatedRecovery":age>p.Horizon?"Horizon":
            b.Cash<b.Reserve && b.Tick-p.StageAt>rules.StrategyTicks?"CapitalReserve":
            p.Plant>0 && building==null?"MissingPlant":null;
        if (end==null && b.Tick-p.StageAt>Math.Max(p.Ready,6*rules.StrategyTicks) && p.Sold==0) end="ReviewDelay";
        if (end!=null)
        {
            b.Portfolio!.Report?.Invoke(new(b.Tick,b.Actor,"Technology","closed",end,p.Plant,p.Product,
                new {Project=p,ObservedGross=p.Paid,EstimatedContribution=estimate,Elapsed=age},true));
            Technology=null; Focus=null; plan.Sector=null;
            TechnologyReview=b.Tick+rules.StrategyTicks*4;
            return false;
        }
        if (building==null)
        {
            plan.Sector=p.Sector;
            plan.InvestAt=b.Tick;
            return true;
        }
        plan.Sector=null;
        var line=b.Lines.FirstOrDefault(l=>l.Id==building.Id.Value);
        if (line==null) return true;
        int level=building.Level;
        long xp=b.O.Development!.Experience.First(x=>x.Industry==p.Sector).Total;
        bool expand=level<3 && b.O.Development.Rules.CanConstructLevel(p.Sector,level+1,xp);
        int target=expand?level+1:Math.Min(level,3);
        string kind=expand?"Expand":"Product";
        if (Focus?.Plant!=line.Id || Focus.Level!=target || Focus.Kind!=kind)
            SetStage(b,p,line.Id,target,kind,expand?type.Levels[target-1].PriceMinor:0);
        return true;
    }

    internal long PracticeBatches(Business b, Line l)
    {
        if (Technology is not {} p || p.Plant!=l.Id || Focus is not {Kind:"Product"} f || l.Recipe.Id!=f.Recipe) return 0;
        if (f.Level==3)
        {
            long joined=b.Development && b.Plan!.Component==p.Product ? b.Plan.KitUnits : 0;
            return Ceil(Math.Max(joined,p.Quantity)-l.Held,l.Recipe.OutputQuantity);
        }
        var dev=b.O.Development!;
        var sector=dev.Rules.Industries.Single(x=>x.Id==p.Sector);
        var recipe=sector.Products.Single(x=>x.RecipeId==l.Recipe.Id);
        long xp=dev.Experience.First(x=>x.Industry==p.Sector).Total;
        return Ceil(dev.Rules.ExpansionThreshold(p.Sector,f.Level+1)-xp,recipe.XpPerUnit*recipe.Quantity);
    }
}


// Погрузка и разгрузка остаются в смете покупок. Считаем только движение.
internal sealed record TechnologyTrip(string Item,Cell Destination,long Loads,bool Launch)
{
    internal static (long Setup,long Recurring)? Times(Cell site,IEnumerable<TechnologyTrip> trips,
        Func<Cell,Cell,long> travel)
    {
        long setup=0, recurring=0;
        foreach (var trip in trips)
        {
            long there=travel(site,trip.Destination), back=travel(trip.Destination,site);
            if (there>=1000000 || back>=1000000) return null;
            long ticks=trip.Loads*(there+back);
            if (trip.Launch) setup+=ticks;
            else recurring+=ticks;
        }
        return (setup,recurring);
    }
}
