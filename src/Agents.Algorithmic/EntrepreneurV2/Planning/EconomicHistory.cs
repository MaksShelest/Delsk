using Simulation.Core;

namespace Agents.Algorithmic;

// Платёж принадлежит владельцу. Проекты хранят границы общего наблюдения, без деления выручки по активам.
internal sealed class ProjectEvidence
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long[]? PriorVehicles { get; init; }
    public long Submitted { get; set; } = -1;
    public long Accepted { get; set; } = -1;
    public long Received { get; set; } = -1;
    public long FirstBatch { get; set; } = -1;
    public long Closed { get; set; } = -1;
    public long BeforeTicks { get; init; }
    public long BeforeUnits { get; init; }
    public long AfterTicks { get; set; }
    public long ObservedUnits { get; set; }
    public long Shop { get; init; }
    public long OldShelfRevenue { get; set; }
    public long ShelfReceipts { get; set; }
    public bool Shared { get; set; }
    public string Attribution { get; set; } = "Unknown";
    public string Comparison { get; set; } = "InsufficientData";

    internal static string Compare(long before,long priorTicks,long after,long ticks) =>
        priorTicks<=0 || ticks<=0 || before==0 ? "InsufficientData" :
        (Int128)after*priorTicks<(Int128)before*ticks ? "BelowBaseline" : "AtBaseline";

    internal static ProjectEvidence Start(Business b,Line l,ControllerBuilding? shop,string? product=null) => new()
    {
        PriorVehicles=b.Portfolio!=null && b.O.Fleet is {} f ? f.Vehicles.Select(v=>v.Vehicle.Id).ToArray():null,
        BeforeTicks=b.Memory.Economy!.Exposure(b.Tick), BeforeUnits=l.Paid,
        Shop=shop?.Id.Value??0, OldShelfRevenue=shop==null ? 0 : Revenue(b.O,shop.Id.Value,product??l.Product)
    };

    private static long Revenue(ControllerObservation o,long id,string item) =>
        o.Retail?.Offers.FirstOrDefault(x=>x.Shelf.Shop==id && x.Shelf.Item==item)?.Revenue??0;

    private bool ShopUse(ControllerObservation o,Project p)
    {
        if (o.Retail is not {} market) return false;
        int open=0;
        bool stocked=false;
        foreach (var listing in market.Offers)
        {
            if (listing.Shelf.Shop!=Shop || listing.Seller!=o.Participant.Id.Value || !listing.Shelf.Open) continue;
            open++;
            if (listing.Shelf.Item==p.Item && (listing.Units>0 || listing.Revenue>OldShelfRevenue)) stocked=true;
        }
        return open>market.Slots(p.InitialLevel) && stocked;
    }

    internal Project Watch(ControllerObservation o,Project p,BusinessMemory memory)
    {
        long now=o.Tick;
        if (Closed>=0 || p.Status=="NotAllocated") return p;
        if (p.Status=="Ordered")
        {
            if (o.Fleet is not {} f) return p;
            var acquired=f.Vehicles.FirstOrDefault(v=>v.Model.Id==p.Model && PriorVehicles?.Contains(v.Vehicle.Id)!=true);
            if (acquired==null)
            {
                if (!f.OwnRequests.IsEmpty || !f.CatalogWaits.IsDefaultOrEmpty) return p;
                memory.Reject($"{p.Goal}:{p.Plant}:{p.Item}:0:0","NotAllocated",now,120);
                Closed=now;
                return p with {Status="NotAllocated"};
            }
            Received=now;
            p=p with { Asset=acquired.Vehicle.Id,ActualCost=acquired.Model.PriceMinor,Status="Acquired" };
            memory.StrategyAt=0;
        }
        var plant=o.Enterprises.FirstOrDefault(e=>e.Id.Value==p.Plant);
        if (memory.Economy?.Recovery!=null && plant!=null &&
            !plant.Workshops.Any(w=>o.Map.Recipes.Any(r=>r.Id==w.RecipeId && r.OutputItem==p.Item)))
            Attribution="ProductChanged";
        if (p.Useful==0)
        {
            var machine=o.Equipment.FirstOrDefault(e=>e.Id.Value==p.Asset);
            var route=o.Retail?.Routes.FirstOrDefault(r=>r.Vehicle==p.Asset);
            bool deployed=p.Goal switch
            {
                "BuyMachine"=>machine?.Deployed==true,
                "BuyTruck"=>route!=null,
                "ExpandEnterprise"=>plant?.Level>p.InitialLevel,
                "OutfitWorkshop"=>plant?.Workshops.Length>p.InitialLines,
                "UpgradeShop"=>o.Buildings.Any(x=>x.Id.Value==Shop && x.Kind==BuildingKind.Shop && x.Level>p.InitialLevel),
                _=>false
            };
            if (deployed && p.Deployed==0)
            {
                if (Received<0) Received=now;
                p=p with {Deployed=now,Status="Deployed"};
            }
            bool used=deployed && p.Goal switch
            {
                "BuyMachine"=>machine!.CompletedCycles>0,
                "BuyTruck"=>route!.DeliveredVolume>0,
                "UpgradeShop"=>ShopUse(o,p),
                _=>plant!.Workshops.Skip(p.InitialLines).Any(w=>w.CompletedBatches>0)
            };
            if (!used)
            {
                if (now-p.Started<p.Horizon) return p;
                if (memory.Economy?.Recovery==null) return p with {Status="Unused"};
                Closed=now;
                return p with {Status=deployed?"Unused":"NotCommissioned"};
            }
            if (p.Goal is "ExpandEnterprise" or "OutfitWorkshop") FirstBatch=now;
            p=p with { Useful=now,Status="Productive",BaselineBatches=plant?.CompletedBatches??0 };
        }
        if (FirstBatch<0 && plant?.CompletedBatches>p.BaselineBatches) FirstBatch=now;
        if (Shop!=0)
        {
            long revenue=Revenue(o,Shop,p.Item);
            if (revenue>OldShelfRevenue)
            {
                ShelfReceipts+=revenue-OldShelfRevenue;
                p=p with {PaidAfterUse=p.PaidAfterUse==0?now:p.PaidAfterUse};
                Attribution="ObservedShopSales";
            }
            OldShelfRevenue=revenue;
        }
        if (now<=p.Useful) return p;
        AfterTicks++;
        if (o.Economics is {Receipts.IsDefaultOrEmpty:false} money)
        foreach (var sale in money.Receipts)
        {
            if (sale.Item!=p.Item) continue;
            ObservedUnits+=sale.Quantity;
            if (Shop==0 && p.PaidAfterUse==0) p=p with {PaidAfterUse=now};
            if (memory.Investments.Any(x=>x!=p && x.Item==p.Item && x.Useful>0 && x.Useful<now &&
                now-x.Useful<=x.Horizon && x.Evidence!=this)) Shared=true;
        }
        if (Shared && Attribution!="ProductChanged") Attribution="SharedObservation";
        bool done=now-p.Useful>=p.Horizon;
        if (done) Closed=now;
        if (done || AfterTicks>=BeforeTicks)
            Comparison=Compare(BeforeUnits,BeforeTicks,ObservedUnits,AfterTicks);
        // Изменение темпа по товару — индикатор, причинная отдача отдельной покупки неизвестна.
        return p with {Status=done?"Closed":Comparison=="InsufficientData"?"InsufficientData":"InUse",
            BusyAfter=memory.BusyTicks-p.BusyBefore,CashChange=o.Account.AvailableMinor-p.BaselineCash,
            Batches=(plant?.CompletedBatches??p.BaselineBatches)-p.BaselineBatches};
    }
}

internal sealed record MarketWindow(string Item,long Period,long Seen,long Offered,long Stocked,long Paid,long Units);

internal sealed class EconomicHistory
{
    public bool Planning { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RecoveryState? Recovery { get; init; }
    public long FirstTick { get; set; } = -1;
    public long Receipts { get; set; }
    public long Payments { get; set; }
    public long SharedPayments { get; set; }
    public List<MarketWindow> Markets { get; init; } = [];
    public PlannerStats Stats { get; init; } = new();

    internal bool Valid() => Markets is { Count:<=64 } && Stats is not null && Stats.Valid() &&
        (Recovery==null || !Planning && Recovery.Valid()) && FirstTick>=-1 && Payments>=SharedPayments && SharedPayments>=0 && Receipts>=0;
    internal long Exposure(long tick) => FirstTick<0 ? 0 : Math.Max(0,tick-Math.Max(FirstTick,Math.Max(0,(tick/250-3)*250))+1);

    internal void Observe(ControllerObservation o,BusinessMemory m)
    {
        if (FirstTick<0) FirstTick=o.Tick;
        if (o.Economics is { Receipts.IsDefaultOrEmpty:false } money)
        foreach (var payment in money.Receipts)
        {
            Payments++;
            Receipts+=payment.Minor;
            int claims=0;
            foreach (var p in m.Investments)
                if (p.Item==payment.Item && p.Useful>0 && p.Useful<o.Tick && o.Tick-p.Useful<=p.Horizon) claims++;
            if (claims>1) SharedPayments++;
        }
        for (int i=0;i<m.Investments.Count;i++)
        {
            var p=m.Investments[i];
            m.Investments[i]=p.Evidence!.Watch(o,p,m);
        }
        Stats.Observe(o);
    }

    // Выборка на границах решений. Нет позиции на складе — нет наблюдения нулевого спроса.
    internal void Sample(Business b)
    {
        foreach (var l in b.Lines.DistinctBy(x=>x.Product))
        {
            long period=b.Tick/250;
            int index=Markets.FindIndex(x=>x.Period==period && x.Item==l.Product);
            var prior=index<0?new MarketWindow(l.Product,period,0,0,0,0,0):Markets[index];
            var paid=b.Memory.Sales.FirstOrDefault(x=>x.Item==l.Product && x.Period==period);
            var next=prior with { Seen=prior.Seen+1, Offered=prior.Offered+(l.Buyers>0?1:0),
                Stocked=prior.Stocked+(l.Held>0?1:0),Paid=paid?.Minor??0,Units=paid?.Units??0 };
            if (index<0) BusinessMemory.Keep(Markets,next,64);
            else Markets[index]=next;
        }
    }
}
