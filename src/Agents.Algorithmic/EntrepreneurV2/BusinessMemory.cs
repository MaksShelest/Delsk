using Simulation.Core;

namespace Agents.Algorithmic;

// Счётчики относятся к конкретному процессу. Работа трактора не сдвигает часы цеха.
internal sealed record Progress(string Key, long Count, long Work, long Changed, long LastCompletion);
internal sealed record Failure(string Key, string Reason, int Count, long Until);
internal sealed record SalesBucket(string Item, long Period, long Units, long Minor);
internal sealed record Project(long Plant, string Goal, string Item, long Cost, long Forecast, long Horizon,
    long Started, long BaselineUnits, long BaselineCash, long Units = 0, long Receipts = 0,
    long CashChange = 0, string Status = "Pending", string Model = "", long ActualCost = 0,
    long BaselineBatches = 0, long Batches = 0, long BusyBefore = 0, long BusyAfter = 0, long Requested = 0,
    long Asset = 0, long Deployed = 0, long Useful = 0, long PaidAfterUse = 0, int InitialLevel = 0,
    int InitialLines = 0)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Commission? Entry { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ProjectEvidence? Evidence { get; init; }
}
internal sealed record Proposal(long Plant, string Goal, string Product, string Model, Cell? Site,
    long Cost, long Benefit, long Horizon, int Risk)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Commission? Entry { get; init; }
}
internal sealed partial class BusinessMemory
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int Integration { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PortfolioMemory? Portfolio { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ProductionMemory? Production { get; set; }

    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EconomicHistory? Economy { get; set; }
    public const int Limit = 128;
    public List<Progress> Processes { get; init; } = [];
    public List<Failure> Failures { get; init; } = [];
    public List<SalesBucket> Sales { get; init; } = [];
    public List<Project> Investments { get; init; } = [];
    public List<Proposal> Proposals { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MarketMemory? Market { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CommerceMemory? Commerce { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TradeMemory? Trade { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public EnterpriseMemory? Enterprise { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ForecastMemory? Forecast { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal Action<GrowthSample>? GrowthObserver {get;set;}
    [System.Text.Json.Serialization.JsonIgnore]
    internal Action<long,long,string>? Interruption {get;set;}
    [System.Text.Json.Serialization.JsonIgnore]
    internal Action<OpportunitySample>? OpportunityObserver { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal Action<long,string,string,string>? Audit { get; set; }
    public long ReceiptTick { get; set; } = -1;
    public long WageReview { get; set; }
    public long StrategyAt { get; set; }
    public string Strategy { get; set; } = "Start";
    public string Review { get; set; } = "Initial";
    public int Plants { get; set; }
    public long Reviews { get; set; }
    public long Decisions { get; set; }
    public long Options { get; set; }
    public long Rejected { get; set; }
    public long Cancelled { get; set; }
    public long Completed { get; set; }
    public long BusyTicks { get; set; }

    internal static void Keep<T>(List<T> rows, T entry, int limit)
    {
        if (rows.Count >= limit) rows.RemoveAt(0);
        rows.Add(entry);
    }

    internal void Update(string key, long count, long work, long tick)
    {
        int i = Processes.FindIndex(p => p.Key == key);
        if (i < 0) Keep(Processes, new(key,count,work,tick,tick), Limit);
        else
        {
            var p = Processes[i];
            if (count != p.Count || work != p.Work)
                Processes[i] = new(key,count,work,tick,count > p.Count ? tick : p.LastCompletion);
        }
    }

    internal long Stalled(string key, long tick) => tick - (Processes.Find(p => p.Key == key)?.Changed ?? tick);

    internal void Observe(ControllerObservation o)
    {
        if (ReceiptTick >= o.Tick) return;
        ReceiptTick = o.Tick;
        Market?.Observe(o,Enterprise);
        Economy?.Observe(o,this);
        if (o.Participant.Busy) BusyTicks++;
        for (int i=0;i<Investments.Count;i++)
        {
            var p=Investments[i];
            if (Economy!=null) continue;
            if (p.Status!="Ordered")
            {
                if (p.Useful==0 && p.Status!="NotAllocated") ObserveUse(o,p,i);
                continue;
            }
            if (o.Fleet is not {} fleet) continue;
            var acquired=fleet.Vehicles.FirstOrDefault(v=>v.Model.Id==p.Model);
            if (acquired!=null)
            {
                Investments[i]=p with { Started=o.Tick,Status="Acquired",Asset=acquired.Vehicle.Id,ActualCost=acquired.Model.PriceMinor,
                    BaselineUnits=Paid(p.Item,o.Tick).Units,BusyBefore=BusyTicks,
                    BaselineBatches=o.Enterprises.FirstOrDefault(e=>e.Id.Value==p.Plant)?.CompletedBatches ?? 0 };
                StrategyAt=0;
                Review="Acquired:"+p.Model;
            }
            else if (fleet.OwnRequests.IsEmpty && fleet.CatalogWaits.IsDefaultOrEmpty)
            {
                Investments[i]=p with {Status="NotAllocated"};
                Reject($"{p.Goal}:{p.Plant}:{p.Item}:0:0","NotAllocated",o.Tick,120);
            }
        }
        if (o.Economics is { Receipts.IsDefaultOrEmpty: false } economy)
        foreach (var payment in economy.Receipts)
        {
            Production?.Industry?.Revenue(payment.Item,payment.Quantity,payment.Minor,o.Tick);
            long period = o.Tick / 250;
            int index = Sales.FindIndex(s => s.Item == payment.Item && s.Period == period);
            if (index < 0) Keep(Sales, new(payment.Item,period,payment.Quantity,payment.Minor), Limit);
            else
            {
                var old = Sales[index];
                Sales[index] = old with { Units = old.Units + payment.Quantity, Minor = old.Minor + payment.Minor };
            }
            if (Economy!=null) continue;
            for (int i = 0; i < Investments.Count; i++)
            {
                var p = Investments[i];
                if (p.Useful>0 && p.Item==payment.Item && p.Useful<o.Tick && p.Useful+p.Horizon>=o.Tick)
                    Investments[i] = p with { Units=p.Units+payment.Quantity, Receipts=p.Receipts+payment.Minor,
                        PaidAfterUse=p.PaidAfterUse==0?o.Tick:p.PaidAfterUse };
            }
        }
        foreach (var e in o.Enterprises)
        {
            if (e.Workshops.IsDefaultOrEmpty) Update("line:"+e.Id.Value,e.CompletedBatches,e.WorkDone,o.Tick);
            else foreach (var w in e.Workshops)
            {
                Update("line:"+w.Id,w.CompletedBatches,w.WorkDone,o.Tick);
                ObserveLine(o,e,w);
            }
        }
        foreach (var m in o.Equipment) Update("mine:"+m.Id.Value,m.CompletedCycles,m.WorkDone,o.Tick);
        if (o.Retail is {} market)
            foreach (var r in market.Routes)
            {
                // Core сохраняет id при смене плана. Собственная команда сбрасывает
                // часы назначения отдельно от часов последней доставки.
                Update("route:"+r.Vehicle,r.Id,0,o.Tick);
                var prior=Processes.Find(x=>x.Key=="delivery:"+r.Vehicle);
                if (prior!=null && r.DeliveredVolume>prior.Count)
                {
                    for (int i=0;i<History.Count;i++)
                        if (o.OwnLogistics.Any(l=>l.VehicleId==r.Vehicle && l.EnterpriseId.Value==History[i].Plant))
                            History[i]=History[i] with { LastDelivery=o.Tick };
                }
                Update("delivery:"+r.Vehicle,r.DeliveredVolume,0,o.Tick);
            }
    }

    // После переназначения дайте новому маршруту время на первый полезный рейс.
    internal bool RouteStalled(long vehicle,long tick,long interval) =>
        Stalled("route:"+vehicle,tick)>interval && Stalled("delivery:"+vehicle,tick)>interval;

    // Одно окно по товару на владельца. Продажи нельзя зачислять каждому цеху целиком.
    internal (long Units,long Minor) Paid(string item, long tick)
    {
        long units = 0, minor = 0;
        foreach (var s in Sales)
            if (s.Item == item && tick / 250 - s.Period is >= 0 and < 4)
            { units += s.Units; minor += s.Minor; }
        return (units,minor);
    }

    private void ObserveUse(ControllerObservation o,Project p,int i)
    {
        var plant=o.Enterprises.FirstOrDefault(e=>e.Id.Value==p.Plant);
        if (plant==null) return;
        var machine=o.Equipment.FirstOrDefault(e=>e.Id.Value==p.Asset);
        var route=o.Retail?.Routes.FirstOrDefault(r=>r.Vehicle==p.Asset);
        bool deployed=p.Goal switch
        {
            "BuyMachine"=>machine?.Deployed==true,
            "BuyTruck"=>route!=null,
            "ExpandEnterprise"=>plant.Level>p.InitialLevel,
            "OutfitWorkshop"=>plant.Workshops.Length>p.InitialLines,
            "UpgradeShop"=>o.Buildings.Any(b=>b.Kind==BuildingKind.Shop && b.Level>p.InitialLevel),
            _=>false
        };
        bool useful=deployed && p.Goal switch
        {
            "BuyMachine"=>machine!.CompletedCycles>0,
            "BuyTruck"=>route!.DeliveredVolume>0,
            "OutfitWorkshop"=>plant.Workshops.Skip(p.InitialLines).Any(w=>w.CompletedBatches>0),
            "ExpandEnterprise"=>plant.Workshops.Length>p.InitialLines &&
                plant.Workshops.Skip(p.InitialLines).Any(w=>w.CompletedBatches>0),
            _=>false
        };
        if (useful) Investments[i]=p with { Status="Productive", Useful=o.Tick,
            Deployed=p.Deployed==0?o.Tick:p.Deployed, BaselineBatches=plant.CompletedBatches };
        else if (deployed && p.Deployed==0) Investments[i]=p with { Status="Deployed", Deployed=o.Tick };
        else if (o.Tick-p.Started>=p.Horizon) Investments[i]=p with { Status="Unused" };
    }

    internal void Assess(ControllerObservation o)
    {
        if (Economy!=null) return;
        for (int i = 0; i < Investments.Count; i++)
        {
            var p = Investments[i];
            long age = o.Tick - p.Useful;
            if (p.Useful == 0 || age <= 0 || p.Status is "AtBaseline" or "Shortfall" or "Ordered" or "NotAllocated") continue;
            bool slow = p.Units * 1000 < p.BaselineUnits * age;
            string status = age >= p.Horizon ? slow ? "Shortfall" : "AtBaseline" :
                age >= 600 ? slow ? "BelowBaseline" : "InUse" : "Productive";
            var plant=o.Enterprises.FirstOrDefault(e=>e.Id.Value==p.Plant);
            Investments[i] = p with { CashChange=o.Account.AvailableMinor-p.BaselineCash, Status=status,
                BusyAfter=BusyTicks-p.BusyBefore, Batches=(plant?.CompletedBatches ?? p.BaselineBatches)-p.BaselineBatches };
        }
    }

    internal bool Avoid(string key, long tick) => Failures.Any(f => f.Key == key && f.Until > tick);
    internal void Reject(string key, string reason, long now, int retry)
    {
        int count = Math.Min(6,1 + (Failures.Find(f => f.Key == key)?.Count ?? 0));
        Failures.RemoveAll(f => f.Key == key);
        long pause = Math.Max(retry,reason is "NoSafeVehiclePath" or "Unreachable" ? 120 : 5);
        // Занятая транспортом клетка может освободиться за один шаг рынка труда.
        // Отказ в движении не должен закрывать все каналы терминала на тысячи тиков.
        long delay = reason is "NoPath" or "InterruptedTravel"
            ? Math.Min(60, Math.Max(5, retry / 4) * count) : Math.Min(2400,pause << (count-1));
        if (Enterprise!=null && reason is "NoPath" or "InterruptedTravel" && count>1)
            delay=Math.Min(480,Math.Max(5,retry/2) << (count-1));
        Keep(Failures,new(key,reason,count,now + delay),32);
        StrategyAt = 0;
        Review = "Rejected:"+reason;
    }
}
