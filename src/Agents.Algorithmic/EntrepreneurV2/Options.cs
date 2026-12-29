using System.Collections.Immutable;
using Simulation.Core;

namespace Agents.Algorithmic;

internal static class Execution
{
    internal static bool Valid(ControllerObservation o, GameAction a) => a.Kind switch
    {
        ActionKind.Transfer => o.Inventories.Any(i=>i.Id==a.Source && Business.Free(i,a.ItemId)>=a.Quantity)
            && o.Inventories.Any(i=>i.Id==a.Destination && i.Capacity-i.OccupiedVolume-i.ReservedCapacity>=
                a.Quantity*o.Map.Items.First(x=>x.Id==a.ItemId).UnitVolume),
        ActionKind.Harvest => o.Resources.Any(r=>r.Position==o.Participant.Position && r.ItemId==a.ItemId &&
            r.Stock-r.Reserved>=a.Quantity && Manual(o,r)),
        ActionKind.SellAvailableToCapital => o.CapitalOffers.Any(b=>b.Id==a.OfferId && b.RemainingQuantity>=a.Quantity &&
            (b.ExpiresAtTick==null || b.ExpiresAtTick>o.Tick)),
        ActionKind.SellCityGoods => o.CityDemand?.Offers.Any(b=>b.ItemId==a.ItemId && b.Quantity>=a.Quantity &&
            b.UnitPriceMinor==a.UnitPriceMinor && b.Municipal==(a.OfferId==2))==true,
        ActionKind.PlaceEquipment => o.Resources.Any(r=>r.Position==o.Participant.Position && r.Owner==o.Participant.Id),
        _ => true
    };
    internal static bool Manual(ControllerObservation o,ResourceSiteView r) =>
        ResourceRightsRules.Manual(ResourceRightsRules.Applies(o.Economics?.ResourceRights),r.Public,r.Owner?.Value,
            r.Tenant?.Value,r.LeaseUntil,o.Participant.Id.Value,o.Tick);
    internal static GameAction Transfer(ControllerInventory from,ControllerInventory to,string item,long q) =>
        new(ActionKind.Transfer,Source:from.Id,Destination:to.Id,ItemId:item,Quantity:q);
    internal static GameAction[] At(Cell from, Cell location, GameAction a) =>
        from==location ? [a] : [new(ActionKind.MoveTo,Target:location),a];
}

internal readonly record struct OpportunitySample(long Tick,long Participant,string Industry,string Item,
    string CandidateAction,string SourceOfDemand,long AvailableDemand,long ExpectedSales,long ExpectedPrice,
    long ImportPrice,long ExportAlternative,long ProductionCost,long Tax,long DeliveryCost,long EstimatedDuration,
    long OpportunityCost,long ExpectedProfit,long Confidence,long RequiredCapital,string SelectedAction,string RejectionReason)
{
    internal long Plant {get;init;}
    internal long Workshop {get;init;}
    internal string? Recipe {get;init;}
}
internal sealed record GrowthSample(long Tick,long Actor,long Plant,string Sector,string Kind,string Recipe,
    string Item,int Level,long Cost,long Demand,long UnitMargin,string Reason,BusinessCase? Focus=null);

internal sealed partial class Options(Business b,Action<AlgorithmicController.ResearchDecision>? trace)
{
    private sealed record Choice(Intent Plan,long Score);
    private readonly List<Choice> choices = [];
    internal IEnumerable<Intent> Candidates => choices.Select(x=>x.Plan);
    private readonly List<string> exclusions = [];
    // Счётчик наблюдателя не попадает в память, оценки и список исключений решения.
    internal Action<long,string,string,string>? MarketObserver { get; init; }
    internal void Market(string goal,string item,string stage)
    {
        if (goal is "PublishNeed" or "Trial" or "Reprice" or "Withdraw" or "OpenShelf" or "StockShelf" or "BuyLocal" or "BuyImport" or "HaulOutput" or "SellCapital")
            MarketObserver?.Invoke(b.Actor,goal,item,stage);
    }
    private List<OpportunitySample>? examples;

    internal void Assess(Line l,string goal,string item,string reason,string source="",long demand=0,long sold=0,
        long price=0,long export=0,long production=0,long tax=0,long duration=0,long opportunity=0,
        long profit=0,long confidence=0,long capital=0,long delivery=0,string? recipe=null)
    {
        if (b.Memory.OpportunityObserver==null) return;
        string industry=b.O.Buildings.FirstOrDefault(x=>x.Id.Value==l.Id)?.TypeId??"";
        long import=b.O.ProductionContent?.Rules.Imports.FirstOrDefault(x=>x.ItemId==item)?.UnitPriceMinor??0;
        (examples??=[]).Add(new(b.Tick,b.Actor,industry,item,goal,source,demand,sold,price,import,export,
            production,tax,delivery,duration,opportunity,profit,confidence,capital,"",reason){Plant=l.Id,Workshop=l.Workshop.Id,Recipe=recipe});
    }

    private void Report(Intent chosen)
    {
        if (examples==null) return;
        foreach (var e in examples)
        {
            bool selected=chosen.Goal==e.CandidateAction && (chosen.Details.Item==e.Item ||
                b.Living!=null && chosen.Goal=="NewIndustry" && chosen.Details.Item==e.SourceOfDemand);
            string why=e.RejectionReason!="" ? e.RejectionReason : selected ? "Chosen" : "OtherPriority";
            b.Memory.OpportunityObserver?.Invoke(e with {SelectedAction=chosen.Goal,RejectionReason=why});
        }
    }

    internal static string PathKey(Cell c) => $"path:{c.X},{c.Z}";

    internal void Exclude(string goal,string reason,Line? line=null,long? actual=null,long? required=null)
    {
        string entry = goal+":"+reason;
        if (exclusions.Count < 6 && !exclusions.Contains(entry)) exclusions.Add(entry);
        trace?.Invoke(new(b.Tick,b.Actor,"NotGenerated",goal,reason,Building:line?.Id,Actual:actual,Required:required));
    }

    internal void Add(Line? line, string goal, string why, string item, long need, long available,
        long benefit, long cost, long duration, int risk, GameAction[] steps, string? key=null,
        int weight=100, Project? project=null,long latest=0)
    {
        if (steps.Length is 0 or >24) return;
        void Reject(string reason,long? actual=null,long? required=null)
        {
            Market(goal,item,reason);
            Exclude(goal,reason,line,actual,required);
        }
        long plant = line?.Id ?? 0;
        key ??= $"{goal}:{plant}:{item}:{steps[^1].Source.Value}:{steps[^1].Destination.Value}";
        if (b.Memory.Avoid(key,b.Tick) || steps.Any(a=>a.Kind==ActionKind.MoveTo && b.Memory.Avoid(PathKey(a.Target),b.Tick)))
        { Reject("RetryLater"); return; }
        if (cost>b.Cash) { Reject("NoCash",b.Cash,cost); return; }
        if (duration<0 || duration>1000000) { Reject("Unreachable"); return; }
        long net = checked((long)((Int128)benefit*(100-risk)/100))-cost;
        if (net<=0 || weight==0) { Reject("InsufficientReturn",net,1); return; }
        long age = line?.Stalled ?? 0;
        // Выгода на занятый такт. Длительность простоя усиливает срочность, но не делает убыток выгодным.
        long urgency = 100 + Math.Min(200,age*100/b.CrisisTicks);
        long score = (long)Int128.Clamp((Int128)net*weight*urgency/(100*(duration+10)),1,long.MaxValue);
        var details = new BusinessDecision(plant,line?.Workshop.Id ?? 0,item,why,need,available,cost,benefit,
            duration,risk,0,b.Memory.Strategy,b.Memory.Review,age,b.Memory.StrategyAt,[]);
        Market(goal,item,"Candidate");
        choices.Add(new(new Intent(goal,key,steps,details,project){Latest=latest},score));
        trace?.Invoke(new(b.Tick,b.Actor,"Candidate",goal,why,score,steps.Length,plant,available,need,steps[0].Kind.ToString()));
    }

    // Дополнительная реализация только в отдельной исследовательской сборке.
    partial void Study(Business business,ref Choice[] ranked);
    internal Action<string,bool>? Measure { get; set; }
    private Choice[] Plan(Choice[] ranked,PlannerStats stats)
    {
        stats.Calls++;
        if (ranked.Length==0 || ranked[0].Plan.Goal!="HaulOutput") return ranked;
        var original=ranked[0];
        var sources=choices.Where(c=>OrderPlanner.IsSupply(c.Plan,original.Plan))
            .OrderByDescending(c=>c.Score).ThenBy(c=>c.Plan.Key,StringComparer.Ordinal).Take(3).ToArray();
        if (sources.Length==0) return ranked;
        var supply=sources[0];
        Measure?.Invoke("conflict",true);
        var comparison=OrderPlanner.Compare(b,original.Plan,supply.Plan,true);
        // Второй путь только с тем же ресурсом и объёмом. При равенстве сохраняем первый.
        int compared=1;
        foreach (var other in sources.Skip(1))
        {
            if (other.Plan.Details.Item!=supply.Plan.Details.Item || other.Plan.Goal!=supply.Plan.Goal ||
                other.Plan.Steps[^1].Quantity!=supply.Plan.Steps[^1].Quantity) continue;
            compared++;
            var alternative=OrderPlanner.Compare(b,original.Plan,other.Plan,true);
            if (alternative.Selected!="P2" || comparison.Selected=="P0" ||
                alternative.Second.Downside<comparison.Chosen.Downside ||
                OrderPlanner.Prefer(comparison.Chosen,alternative.Second)!="P2") continue;
            supply=other;
            comparison=alternative;
        }
        comparison=comparison with {Sources=compared};
        stats.Record(b,comparison);
        Measure?.Invoke("conflict",false);
        if (comparison.Selected=="P2") return [supply,..ranked.Where(x=>x!=supply).Take(3)];
        if (comparison.Selected=="P3")
        {
            var wait=original.Plan with {Goal="WaitForBatch",Steps=[],
                Details=original.Plan.Details with {Constraint="BatchDue"}};
            return [new(wait,0),..ranked.Take(3)];
        }
        return ranked;
    }

    internal (Intent,ImmutableArray<UtilityScore>) Select(long next,Func<Business,StrategicOption[],int>? select=null)
    {
        b.Memory.Options+=choices.Count;
        b.Memory.Decisions++;
        var pool=b.Recovery==null ? choices : choices.Where(c=>c.Plan.Project==null);
        var ranked=pool.OrderByDescending(c=>c.Score).ThenBy(c=>c.Plan.Key,StringComparer.Ordinal).Take(4).ToArray();
        if (b.Recovery is {} recovery) ranked=Projects(ranked,recovery);
        Study(b,ref ranked);
        if (b.Recovery is {} updated) ranked=Dispatch(ranked,updated);
        if (b.Memory.Economy is {Planning:true} economy) ranked=Plan(ranked,economy.Stats);
        if (b.Memory.Market!=null && ranked.Length>0) ranked=MarketTrip(ranked);
        if (select!=null && b.Development && ranked.Length>0) ranked=SelectStrategy(ranked,select);
        var scores = ranked.Select(c=>new UtilityScore(c.Plan.Goal,c.Plan.Details.Constraint,c.Score,c.Plan.Steps.Length)).ToImmutableArray();
        if (ranked.Length>0)
        {
            var p=ranked[0].Plan;
            Report(p);
            if (b.ForecastOrders && b.Portfolio?.Report is {} log)
            {
                if (p.Project is {Goal:"BuyTruck"} truck)
                    log(new(b.Tick,b.Actor,"VehicleChoice","selected",truck.Model,truck.Plant,truck.Item,
                        new {truck.Model,truck.Horizon,truck.Forecast,truck.Cost,truck.Entry},true));
                if (b.Memory.Economy?.Stats.Last is {} order && order.Tick==b.Tick &&
                    (p.Goal=="WaitForBatch" || order.Selected=="P2" && order.ExpectedArrival>=order.Deadline))
                    log(new(b.Tick,b.Actor,"Departure","selected",order.Reason,order.Plant,order.Item,
                        new {order.Selected,order.Deadline,order.ExpectedArrival,order.Sources,
                            order.Chosen.OwnerTicks,order.Chosen.Units,order.Chosen.Flow,order.First.Idle,
                            Alternative=order.First.Flow},true));
            }
            if (b.ForecastOrders && p.Steps.FirstOrDefault(x=>x.Mandate?.Target!=null ||
                x.Kind==ActionKind.OfferWholesale || x.Kind==ActionKind.PublishNeed && x.Quantity>0) is {} quote)
                b.Portfolio!.Report?.Invoke(new(b.Tick,b.Actor,"OrderTerms","selected",p.Details.Constraint,
                    p.Details.Plant,p.Details.Item,new {quote.Quantity,quote.UnitPriceMinor,quote.MaximumPriceMinor,
                    quote.Wholesale,quote.Mandate?.Target,p.Details.Need,p.Details.Available},true));
            if(b.Portfolio is {Report:{} diary} pbook && (pbook.EfficiencyStage!=null || pbook.Stable) &&
                (p.Project!=null || p.Goal is "NewIndustry" or "DispatchPaid" or "DispatchPurchase" or
                    "DispatchDistribution" or "Delegate" or "ResumeFreight" or "UpgradeShop"))
                diary(new(b.Tick,b.Actor,"DecisionReview","compared",p.Goal,p.Details.Plant,p.Details.Item,
                    new {b.Cash,Reserve=Investment.WorkingCapital(b),Owner=b.Opportunity,
                        Alternatives=ranked.Select(c=>new {c.Plan.Goal,c.Score,c.Plan.Details.Item,
                            c.Plan.Details.Duration,c.Plan.Details.RiskPercent,c.Plan.Details.Constraint,
                            OwnerMinor=b.TimeCost(c.Plan.Details.Duration)}).ToArray()},true));
            Market(p.Goal,p.Details.Item,"Chosen");
            if (b.Recovery?.Last is {} evaluation && evaluation.Tick==b.Tick)
                p=p with {Details=p.Details with {Review="Investment "+System.Text.Json.JsonSerializer.Serialize(evaluation,SimulationJson.Options)}};
            if (b.Memory.Economy?.Stats.Last is {} comparison && comparison.Tick==b.Tick)
                p=p with { Details=p.Details with {Review="E631 "+System.Text.Json.JsonSerializer.Serialize(comparison,SimulationJson.Options)} };
            if (b.Industry?.Focus is {} growth && (p.Goal is "NewIndustry" or "ExpandEnterprise" or "ModernizeWorkshop"
                or "PrepareGrowth" || p.Details.Constraint is "FundedTrial" or "TrialMaterial" or "WearMaterial" or "Trial" or "ExpansionMaterials"))
                p=p with {Details=p.Details with {Review="V12 "+System.Text.Json.JsonSerializer.Serialize(growth,SimulationJson.Options)}};
            trace?.Invoke(new(b.Tick,b.Actor,"Chosen",p.Goal,p.Details.Constraint,ranked[0].Score,p.Steps.Length,p.Details.Plant));
            b.Memory.Enterprise?.Record(b,p,choices.Count,exclusions);
            return (p with { Details=p.Details with { Options=choices.Count,Excluded=[..exclusions] } },scores);
        }
        if (decline!=null) return (decline,[]);
        var stalled=b.Lines.MaxBy(l=>l.Stalled);
        string reason=stalled?.Blocker ?? (b.O.Development?.Projects.Length>0 ? "Construction" : "NoFeasibleStart");
        if (stalled!=null)
        {
            if (exclusions.Any(x=>x.EndsWith(":RetryLater",StringComparison.Ordinal))) reason="NavigationRetry";
            else if (exclusions.Any(x=>x.EndsWith(":Reserve",StringComparison.Ordinal))) reason="Liquidity";
            else if (stalled.InProcess && stalled.Blocker=="Working") reason="BatchInProgress";
            else if (stalled.Full || stalled.Held>0 && stalled.Buyers==0) reason="AwaitingBuyer";
            else if (exclusions.Any(x=>x.StartsWith("Supply:Regeneration:",StringComparison.Ordinal))) reason="AwaitingRegeneration";
            else if (stalled.Stalled>=b.CrisisTicks && exclusions.Count==0) reason="BlockedPlan";
        }
        var idle=new Intent("Idle","",[],new(stalled?.Id ?? 0,stalled?.Workshop.Id ?? 0,stalled?.Product ?? "",reason,
            0,b.Cash,0,0,next-b.Tick,0,0,b.Memory.Strategy,b.Memory.Review,stalled?.Stalled ?? 0,next,[..exclusions]),null);
        Report(idle);
        b.Memory.Enterprise?.Record(b,idle,0,exclusions);
        return (idle,scores);
    }
}
