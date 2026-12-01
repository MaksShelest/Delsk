using System.Collections.Immutable;

namespace Simulation.Core;

/// <summary>Audit data for explicit Developer and research host actions.</summary>
public record ResearchModification(long Sequence,long Tick,long AfterCommandCount,string Kind,ParticipantId Actor,
    InventoryId Inventory,string Item,long OldValue,long NewValue,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int TravelQuantum=0);

public sealed partial class SimulationEngine
{
#if DELSK_DEVELOPER
    public const bool IsDeveloperBuild=true;
#else
    public const bool IsDeveloperBuild=false;
#endif
    private readonly List<ResearchModification> _researchModifications=[];
    public ImmutableArray<ResearchModification> ResearchModifications => [.._researchModifications];
    public bool ResearchModified => _researchModifications.Count>0;
    internal const string ResearchContinuation = "ContinueAfterElectionVictory";
    internal const string ResearchHiringRule = "ResearchHiringRule";
    internal bool HasResearchContinuation => _researchModifications.Any(m => m.Kind == ResearchContinuation);
    internal bool HasDeveloperInterventions => _researchModifications.Any(m => m.Kind != ResearchContinuation);

    // Hosting exposes this boundary only to the Developer and Research composition roots.
    internal void ContinueResearchAfterVictory(ParticipantId researcher, long commandCount, ResearchModification? expected = null)
    {
        if (_electionMode != ElectionMode.Victory || _stepping || !HasCommittedBoundary() || WaitingForBallots ||
            !_actors.ContainsKey(researcher.Value) || _researchModifications.Count >= 1024 || commandCount < 0)
            throw new InvalidOperationException("UnsafeElectionContinuationBoundary");
        var edit = new ResearchModification(_researchModifications.Count + 1, Tick, commandCount,
            ResearchContinuation, researcher, default, "", 0, 1, _travelQuantum);
        if (expected is not null && expected != edit) throw new CheckpointException("InterventionReplayMismatch");
        _researchModifications.Add(edit);
        _phase = 9;
        Emit("ResearchModified", researcher.Value, edit.Sequence, quantity: 1, reason: ResearchContinuation);
        StartSandbox(null, reason: ResearchContinuation);
    }

    internal void ChangeResearchHiringRule(ParticipantId researcher, int exponent, long commandCount, ResearchModification? expected = null)
    {
        if (_config.Id != "hidden-hiring" || exponent is < 1 or > 3 || _stepping || !HasCommittedBoundary() ||
            WaitingForBallots || !_actors.ContainsKey(researcher.Value) || _researchModifications.Count >= 1024 || commandCount < 0)
            throw new InvalidOperationException("UnsafeHiringResearchBoundary");
        var edit = new ResearchModification(_researchModifications.Count + 1, Tick, commandCount,
            ResearchHiringRule, researcher, default, "", EconomyRules.WageAttractionExponent, exponent, _travelQuantum);
        if (expected is not null && expected != edit) throw new CheckpointException("InterventionReplayMismatch");
        _researchModifications.Add(edit);
        _phase = 9;
        Emit("ResearchModified", researcher.Value, edit.Sequence, quantity: edit.NewValue - edit.OldValue, reason: edit.Kind);
    }

    private bool IsResearchSandboxEvent(SimulationEvent e) => e.Type == "SandboxStarted" && e.Phase == 9 &&
        e.ActorId is null && e.CommandId is null && e.ReasonCode == ResearchContinuation &&
        e.EntityId == _firstVictory?.Election.Value && _researchModifications.Any(m => m.Kind == ResearchContinuation && m.Tick == e.Tick);
    private long ResearchStockDelta(string item)=>_researchModifications.Where(m=>m.Kind=="Stock" && m.Item==item).Sum(m=>checked(m.NewValue-m.OldValue));
    private int? ResearchWageExponent=>_researchModifications.LastOrDefault(m=>m.Kind is "WageExponent" or ResearchHiringRule) is { } m ? checked((int)m.NewValue) : null;
    private bool IsResearchEvent(SimulationEvent e)=>e.Type=="ResearchModified" && e.Phase==9 &&
        _researchModifications.Any(m=>m.Sequence==e.EntityId && m.Tick==e.Tick && m.Kind==e.ReasonCode && m.Actor==e.ActorId && m.NewValue-m.OldValue==e.Quantity);
    private void ValidateResearchAudit()
    {
#if !DELSK_DEVELOPER
        if(_researchModifications.Any(m => m.Kind is not (ResearchContinuation or ResearchHiringRule)))throw new CheckpointException("DeveloperSessionUnsupported");
#endif
        if(_researchModifications.Count(m => m.Kind == ResearchContinuation) > 1 ||
            _researchModifications.Count>1024 || _researchModifications.Where((m,i)=>m.Sequence!=i+1 || m.Tick<0 || m.Tick>Tick ||
            m.TravelQuantum is <0 or >=SimulationEngine.TravelQuantaPerTick || m.AfterCommandCount<0 || m.OldValue<0 || m.NewValue<0 || !_actors.ContainsKey(m.Actor.Value) ||
            m.Kind is not ("Money" or "Stock" or "WageExponent" or "HumanSelfBallot" or "IndustryExperience" or ResearchContinuation or ResearchHiringRule) ||
            (m.Kind == ResearchContinuation && (m.Tick != _sandboxStartedAtTick || m.Inventory != default || m.Item != "" || m.OldValue != 0 || m.NewValue != 1 ||
                !EventsOfType("SandboxStarted").Any(IsResearchSandboxEvent))) ||
            (m.Kind == ResearchHiringRule && (_config.Id != "hidden-hiring" || m.Inventory != default || m.Item != "" ||
                m.OldValue != (_researchModifications.Take(i).LastOrDefault(prior => prior.Kind is "WageExponent" or ResearchHiringRule)?.NewValue
                    ?? (_config.Economy ?? new()).WageAttractionExponent) ||
                m.NewValue is < 1 or > 3)) ||
            (m.Kind=="IndustryExperience" && (Development is null || !Development.Industries.Any(i=>i.Id==m.Item))) ||
            (m.Kind=="Stock" && (!_items.ContainsKey(m.Item) || !_economy.Inventories.TryGetValue(m.Inventory.Value,out var inv) || inv.Owner!=m.Actor.Value)) ||
            (m.Kind=="WageExponent" && (m.NewValue<1 || m.NewValue>5)) || (i>0 && (m.Tick<_researchModifications[i-1].Tick || m.AfterCommandCount<_researchModifications[i-1].AfterCommandCount))).Any() ||
            _events.Count(e=>e.Type=="ResearchModified")!=_researchModifications.Count || _events.Where(e=>e.Type=="ResearchModified").Any(e=>!IsResearchEvent(e)))
            throw new CheckpointException("InvalidResearchAudit");
    }
}
