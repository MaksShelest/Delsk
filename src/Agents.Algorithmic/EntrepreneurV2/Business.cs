using Simulation.Core;

namespace Agents.Algorithmic;

internal sealed record Line(EnterpriseView Plant, WorkshopView Workshop, RecipeDefinition Recipe,
    ControllerInventory Input, ControllerInventory Output, ConditionView? Service, EmploymentView? Group,
    long Stalled, long BatchCost, long Price, long Buyers, long Paid, long Held, bool Full, string Blocker)
{
    internal long Id => Plant.Id.Value;
    internal string Product => Recipe.OutputItem;
    internal long Margin => Price * Recipe.OutputQuantity - BatchCost;
    internal bool InProcess => Workshop.BatchId != 0;
}

internal sealed class Business
{
    internal readonly ControllerObservation O;
    internal readonly ControllerSettings Settings;
    internal readonly BusinessMemory Memory;
    internal readonly ControllerInventory Bag;
    internal readonly Line[] Lines;
    internal int Stage => O.Retail?.Supply==null ? 0 : Memory.Integration;
    private Dictionary<long,long>? batches;
    internal Dictionary<long,long> Batches => batches??=[];
    private HashSet<long>? series;
    internal void FundSeries(Line line) => (series??=[]).Add(line.Workshop.Id);
    internal bool PlansSeries(Line line) => Balanced || series?.Contains(line.Workshop.Id)==true;
    internal ProductionMemory? Plan => Memory.Production;
    internal GrowthMemory? Industry => Plan?.Industry;
    internal LivingRules? Living => Stage>=7 ? O.Retail?.Supply?.Living : null;
    internal PortfolioMemory? Portfolio => Memory.Portfolio;
    internal bool Development => Portfolio?.Development==true;
    internal bool Stable => Portfolio?.Stable==true;
    internal bool ForecastOrders => Stable || Balanced;
    internal bool Balanced => Portfolio?.Balanced==true;
    internal bool Cooperative => Portfolio?.Measured==true;
    private OwnerValue? opportunity;
    internal OwnerValue Opportunity => opportunity??=OwnerValue.Measure(this);
    // Только для сравнения способов перевозки. Лимиты закупок остаются на шкале V14.
    internal long HaulTime(long ticks) => Stable ? Opportunity.Cost(ticks) : TimeCost(ticks);
    internal long TimeCost(long ticks) => Portfolio?.EfficiencyStage==null ?
        LocalTrade.TimeCost(ticks) : Opportunity.Cost(ticks);
    // Объявленная цена должна выдержать получение в следующем окне.
    // Держим единый ориентир V14 для оферт, отделяя её от оценки
    // личных задач. При выборе водителя оцениваем конкретное текущее действие.
    internal long TradeTime(long ticks) => Portfolio?.Cooperative==true ? LocalTrade.TimeCost(ticks) : TimeCost(ticks);
    internal bool Coordinated => Stage==6;
    private readonly Dictionary<(Cell, Cell), long>? trips;
    internal Dictionary<(Cell, Cell, long, string, Cell?, bool), FreightLeg?>? Legs { get; }
    internal ForecastMemory? Forecast => Memory.Forecast;
    private readonly Dictionary<string,MarketOutlook>? outlooks;
    internal MarketOutlook Outlook(string item)
    {
        if (outlooks!.TryGetValue(item,out var known)) return known;
        return outlooks[item]=Forecast!.Estimate(this,item);
    }
    internal RecoveryState? Recovery => Memory.Economy?.Recovery;
    internal long Cash => O.Account.AvailableMinor;
    internal long Reserve => Settings.CashReserveMinor * (Settings.SavingWeight ?? 100) / 100;
    internal long CrisisTicks => Math.Max(120,Settings.DecisionIntervalTicks * 6);
    internal int Depth => Settings.Difficulty switch { NpcDifficulty.Easy => 2, NpcDifficulty.Hard => 6, _ => 4 };
    internal long Tick => O.Tick;
    internal long Actor => O.Participant.Id.Value;

    internal Business(ControllerObservation o, ControllerSettings settings, BusinessMemory memory)
    {
        var source=o.Map.Recipes;
        if (memory.Production is {} production)
        {
            // Меняем только частную оценку планов. При каждом решении берём
            // исходные разрешённые рецепты, без повторного масштабирования.
            if (o.Economics?.Workshops?.Trial is {} trial)
                o=o with { Map=o.Map with { Recipes=production.Estimates(source,trial) } };
            trips=[];
            Legs=[];
        }
        // Core опускает основной ресурс класса в компактном снимке.
        // Восстанавливаем его только в частном представлении V13.
        if(memory.Portfolio!=null && o.Equipment.Any(m=>m.Deployed==true && m.ResourceItem==null))
            o=o with {Equipment=[..o.Equipment.Select(m=>m.Deployed==true && m.ResourceItem==null ?
                m with {ResourceItem=o.EquipmentTypes.First(t=>t.Id==m.TypeId).ItemId}:m)]};
        O = o;
        Settings = settings;
        Memory = memory;
        if (Forecast!=null) outlooks=new(StringComparer.Ordinal);
        Bag = Store(o.Participant.InventoryId);
        Plan?.Observe(this);
        Lines = o.Enterprises.OrderBy(e=>e.Id.Value).SelectMany(e=>Workshops(e).OrderBy(w=>w.Id)
            .Select(w=>Inspect(e,w))).ToArray();
        if (Plan!=null) ProductionPlan.Allocate(this);
    }

    private static IEnumerable<WorkshopView> Workshops(EnterpriseView e) => !e.Workshops.IsDefaultOrEmpty
        ? e.Workshops : [new WorkshopView(e.Id.Value,new(e.Id.Value),e.RecipeId,e.Enabled,e.Staff,
            e.ReasonCode,e.BatchId,e.WorkDone,e.WorkRequired,e.CompletedBatches,0,null,100)];

    internal ControllerInventory Store(InventoryId id) => O.Inventories.First(s=>s.Id==id);
    internal static long Free(ControllerInventory i,string item)
    {
        long quantity=0;
        foreach (var s in i.Stock)
            if (s.ItemId==item) quantity=checked(quantity+(s.Quantity-s.Reserved));
        return quantity;
    }

    // Эти данные живут только в одном неизменяемом наблюдении. Резервы
    // стратегии могут измениться внутри решения, поэтому их не кэшируем.
    private Dictionary<string,long>? stockByItem;
    internal long? WorkingReserve;
    internal long ProductionStock(string item)
    {
        stockByItem??=new(StringComparer.Ordinal);
        if (stockByItem.TryGetValue(item,out long known)) return known;
        long stock=0;
        foreach (var store in O.Inventories)
            if (store.Id==Bag.Id || O.Enterprises.Any(x=>x.InputId==store.Id || x.OutputId==store.Id))
                stock+=Free(store,item);
        return stockByItem[item]=stock;
    }

    private (long Price,long Volume) Item(string id)
    {
        foreach (var item in O.Map.Items)
            if (item.Id==id) return (item.BasePriceMinor,item.UnitVolume);
        throw new InvalidOperationException("Unknown item "+id);
    }

    internal long Base(string item) => Item(item).Price;
    internal long Volume(string item) => Item(item).Volume;
    internal long Room(ControllerInventory i,string item) => (i.Capacity-i.OccupiedVolume-i.ReservedCapacity)/Volume(item);
    internal IEnumerable<CapitalOfferView> Orders(string item) => O.CapitalOffers.Where(a=>a.ItemId==item &&
        a.RemainingQuantity>0 && (a.ExpiresAtTick==null || a.ExpiresAtTick>Tick)).OrderByDescending(a=>a.UnitPriceMinor).ThenBy(a=>a.Id);
    internal long Travel(Cell from,Cell to)
    {
        if (from==to) return 0;
        if (trips==null) return AlgorithmicController.TravelTicks(O,from,to);
        if (trips.TryGetValue((from,to),out long value)) return value;
        long duration=AlgorithmicController.TravelTicks(O,from,to);
        if (trips.Count<128) trips[(from,to)]=duration;
        return duration;
    }
    internal bool Preparing(Line l) => O.Development?.Preparing.Contains(l.Id)==true;
    internal long Expense(RecipeDefinition r, long wage, int level, long price)
    {
        if (Memory.Economy!=null) return Economics.Quote(this,r,wage,level,price*r.OutputQuantity,0,0,0).Cost;
        long cost = WorkshopRules.Payroll(O.Economics?.Workshops,Math.Max(1,wage),r.RequiredStaff*r.FullStaffTicks)
            + r.EnergyPerBatchMinor;
        if (O.Economics?.Industry is not {} p) return cost;
        int per = p.PerBox(r.OutputItem,level);
        long gross = r.OutputQuantity*price;
        long parts = IndustrialRules.Upkeep(level).Sum(i=>Base(i.ItemId)*i.Quantity);
        return cost + (per>0 ? (r.OutputQuantity*Base("box")+per-1)/per : 0) +
            p.TaxOn(gross).Tax + parts*r.FullStaffTicks*180*p.PlantUse/10000000;
    }

    private Line Inspect(EnterpriseView e, WorkshopView w)
    {
        var r = O.Map.Recipes.First(x=>x.Id==w.RecipeId);
        if (Plan!=null && O.Economics?.Workshops?.Trial is {} trial)
            r=r with { FullStaffTicks=Plan.Next(r.Id,trial,w.CompletedBatches) };
        if (O.Economics?.Workshops is { IndustrialPace: >0 } rules)
            r=r with {FullStaffTicks=rules.BatchTicks(r,e.Level)};
        var input = Store(e.InputId);
        var output = Store(e.OutputId);
        var group = O.EmploymentGroups.FirstOrDefault(g=>g.Id==w.GroupId);
        string item = r.OutputItem;
        var paid = Memory.Paid(item,Tick);
        var orders = Orders(item).ToArray();
        long external = orders.Sum(a=>a.RemainingQuantity);
        var city = O.CityDemand?.Offers.Where(a=>a.ItemId==item && a.Quantity>0).MaxBy(a=>a.UnitPriceMinor);
        long local = O.Retail?.Demand.Where(d=>d.Buyer!=Actor && d.Item==item).Sum(d=>d.Funded) ?? 0;
        if (Memory.Market!=null && O.Retail is {Residents.IsDefault:false} market)
            local+=market.Residents.Where(r=>r.ItemId==item).Sum(r=>r.Quantity);
        if(Stage>0)
            local+=O.Retail!.InstitutionalOrders.Where(x=>x.Status=="Open" && x.Deadline>Tick && x.Item==item).Sum(x=>x.Remaining);
        long buyers = external + local + (city?.Quantity ?? 0);
        if (O.ProvincialProgram is {Status:"Open",NextStep:"sell"}) buyers = Math.Max(buyers,r.OutputQuantity);
        long price = Math.Max(city?.UnitPriceMinor ?? 0,orders.FirstOrDefault()?.UnitPriceMinor ?? 0);
        if (paid.Units > 0) price = (price + 2*(paid.Minor/paid.Units))/(price>0 ? 3 : 2);
        if (price==0 && buyers>0) price = Base(item);
        if (Memory.Trade!=null)
        {
            long extra=InventoryPolicy.ExtraDemand(this,item,r.OutputQuantity,price);
            if (extra>local)
            {
                buyers+=extra-local;
                if (price==0) price=Memory.Trade.Find(item)!.Price;
            }
        }
        if (Forecast!=null && Settings.TradeEnabled)
        {
            var forecast=Outlook(item);
            long expected=forecast.Volume(Tick+r.FullStaffTicks)*forecast.Confidence/100;
            buyers=Math.Max(buyers,external+expected);
            if (expected>0 && forecast.Ceiling>0)
            {
                long ask=OpportunityPolicy.Ask(Base(item),forecast.Ceiling,forecast.Confidence,forecast.Competitors,0,0,0);
                long units=Math.Min(expected,r.OutputQuantity);
                price=Math.Max(price,(units*ask+(r.OutputQuantity-units)*price)/r.OutputQuantity);
            }
        }
        if (Plan!=null) (buyers,price)=Plan.Forecast(this,r,buyers,price,orders);
        long cost = Expense(r,w.BatchWageMinor ?? group?.WageMinor ?? Settings.BaseWageMinor,e.Level,price);
        long held = O.Inventories.Sum(i=>Free(i,item));
        bool full = w.ReasonCode=="NoOutputSpace" || (!w.Enabled || w.BatchId==0) && Room(output,item)<r.OutputQuantity;
        var service = O.Retail is { Service.IsDefaultOrEmpty:false } m ? m.Service.FirstOrDefault(a=>a.Kind=="plant" && a.Id==e.Id.Value) : null;
        string blocker = w.ReasonCode=="NoBoxes" ? w.ReasonCode : full ? "NoOutputSpace" :
            !w.Enabled ? "Paused" : w.ReasonCode;
        return new(e,w,r,input,output,service,group,Memory.Stalled("line:"+w.Id,Tick),cost,price,buyers,paid.Units,held,full,blocker);
    }
}
