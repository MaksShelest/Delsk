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

internal sealed class Options(Business b,Action<AlgorithmicController.ResearchDecision>? trace)
{
    private sealed record Choice(Intent Plan,long Score);
    private readonly List<Choice> choices = [];
    private readonly List<string> exclusions = [];
    internal static string PathKey(Cell c) => $"path:{c.X},{c.Z}";

    internal void Exclude(string goal,string reason,Line? line=null,long? actual=null,long? required=null)
    {
        string entry = goal+":"+reason;
        if (exclusions.Count < 6 && !exclusions.Contains(entry)) exclusions.Add(entry);
        trace?.Invoke(new(b.Tick,b.Actor,"NotGenerated",goal,reason,Building:line?.Id,Actual:actual,Required:required));
    }

    internal void Add(Line? line, string goal, string why, string item, long need, long available,
        long benefit, long cost, long duration, int risk, GameAction[] steps, string? key=null,
        int weight=100, Project? project=null)
    {
        if (steps.Length is 0 or >24) return;
        long plant = line?.Id ?? 0;
        key ??= $"{goal}:{plant}:{item}:{steps[^1].Source.Value}:{steps[^1].Destination.Value}";
        if (b.Memory.Avoid(key,b.Tick) || steps.Any(a=>a.Kind==ActionKind.MoveTo && b.Memory.Avoid(PathKey(a.Target),b.Tick)))
        { Exclude(goal,"RetryLater",line); return; }
        if (cost>b.Cash) { Exclude(goal,"NoCash",line,b.Cash,cost); return; }
        if (duration<0 || duration>1000000) { Exclude(goal,"Unreachable",line); return; }
        long net = benefit*(100-risk)/100-cost;
        if (net<=0 || weight==0) { Exclude(goal,"InsufficientReturn",line,net,1); return; }
        long age = line?.Stalled ?? 0;
        // Выгода на занятый такт. Длительность простоя усиливает срочность, но не делает убыток выгодным.
        long urgency = 100 + Math.Min(200,age*100/b.CrisisTicks);
        long score = (long)Int128.Clamp((Int128)net*weight*urgency/(100*(duration+10)),1,long.MaxValue);
        var details = new BusinessDecision(plant,line?.Workshop.Id ?? 0,item,why,need,available,cost,benefit,
            duration,risk,0,b.Memory.Strategy,b.Memory.Review,age,b.Memory.StrategyAt,[]);
        choices.Add(new(new(goal,key,steps,details,project),score));
        trace?.Invoke(new(b.Tick,b.Actor,"Candidate",goal,why,score,steps.Length,plant,available,need,steps[0].Kind.ToString()));
    }

    internal (Intent,ImmutableArray<UtilityScore>) Select(long next)
    {
        b.Memory.Options+=choices.Count;
        b.Memory.Decisions++;
        var ranked = choices.OrderByDescending(c=>c.Score).ThenBy(c=>c.Plan.Key,StringComparer.Ordinal).Take(4).ToArray();
        var scores = ranked.Select(c=>new UtilityScore(c.Plan.Goal,c.Plan.Details.Constraint,c.Score,c.Plan.Steps.Length)).ToImmutableArray();
        if (ranked.Length>0)
        {
            var p=ranked[0].Plan;
            trace?.Invoke(new(b.Tick,b.Actor,"Chosen",p.Goal,p.Details.Constraint,ranked[0].Score,p.Steps.Length,p.Details.Plant));
            return (p with { Details=p.Details with { Options=choices.Count,Excluded=[..exclusions] } },scores);
        }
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
        return (new("Idle","",[],new(stalled?.Id ?? 0,stalled?.Workshop.Id ?? 0,stalled?.Product ?? "",reason,
            0,b.Cash,0,0,next-b.Tick,0,0,b.Memory.Strategy,b.Memory.Review,stalled?.Stalled ?? 0,next,[..exclusions]),null),scores);
    }
}
