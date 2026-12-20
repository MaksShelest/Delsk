using System.Collections.Immutable;
using System.Text.Json;
using Simulation.Core;

namespace Agents.Algorithmic;

public static class AlgorithmPolicies
{
    public static IController Restore(ControllerCheckpoint c) => c.Kind == EntrepreneurController.Kind
        ? EntrepreneurController.Restore(c) : AlgorithmicController.Restore(c);
}

internal sealed record Intent(string Goal, string Key, GameAction[] Steps, BusinessDecision Details, Project? Project);
internal sealed record EntrepreneurState(ControllerSettings Settings, BusinessMemory Memory)
{
    public Intent? Active { get; set; }
    public int Step { get; set; }
    public string? Pending { get; set; }
    public long NextDecision { get; set; }
    public Cell? ExpectedArrival { get; set; }
    public string LastWait { get; set; } = "";
    public long WaitReport { get; set; }
}

public sealed class EntrepreneurController : IController
{
    public const string Kind = "entrepreneur-v2";
    public const int StateVersion = 1;
    private readonly EntrepreneurState state;
    internal BusinessMemory Memory => state.Memory;
    public ParticipantId Actor => new(state.Settings.ActorId);
    public bool UsesEconomicPlanning => true;
    public bool UsesSaleFeedback => true;
    internal Action<string,bool>? Phase { get; set; }
    public Action<AlgorithmicController.ResearchDecision>? ResearchObserver { get; set; }

    public EntrepreneurController(ControllerSettings settings) : this(new EntrepreneurState(settings,new())) {}
    private EntrepreneurController(EntrepreneurState saved)
    {
        if (saved.Settings.Reference != null) throw new ArgumentException("Reference strategy requires V1");
        AlgorithmicController.ValidateSettings(saved.Settings);
        state = saved;
    }

    public ControllerCheckpoint Capture() => new(Kind,StateVersion,Actor,
        JsonSerializer.Serialize(state,SimulationJson.Options),state.Pending is {} id ? [id] : []);

    public static EntrepreneurController Restore(ControllerCheckpoint c)
    {
        if (c.Kind != Kind || c.Version != StateVersion) throw new CheckpointException("UnknownControllerVersion");
        try
        {
            var s = JsonSerializer.Deserialize<EntrepreneurState>(c.StateJson,SimulationJson.Options)
                ?? throw new CheckpointException("EmptyControllerState");
            if (s.Settings.ActorId != c.Actor.Value || s.Step < 0 ||
                (s.Active == null ? s.Step != 0 || s.Pending != null :
                    s.Step >= s.Active.Steps.Length || s.Active.Steps.Length > 24) ||
                !c.PendingCommandIds.SequenceEqual(s.Pending == null ? Array.Empty<string>() : [s.Pending]) ||
                s.Memory.Processes.Count > BusinessMemory.Limit || s.Memory.Sales.Count > BusinessMemory.Limit ||
                s.Memory.History.Count > BusinessMemory.Limit || s.Memory.Supplies.Count > BusinessMemory.Limit ||
                s.Memory.Failures.Count > 32 || s.Memory.Investments.Count > 16 || s.Memory.Proposals.Count > 32)
                throw new CheckpointException("InvalidControllerState");
            return new(s);
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or NullReferenceException)
        { throw new CheckpointException("InvalidControllerState",ex); }
    }

    public void CommandSubmitted(string commandId)
    {
        if (state.Active == null || state.Pending != null) throw new InvalidOperationException("Unexpected controller submission");
        state.Pending = commandId;
    }

    private void Clear() { state.Pending = null; state.Active = null; state.Step = 0; }
    private static ControllerDecision Wait(string why) => new("Idle",why,[],false);

    private bool Feedback(ControllerObservation o, ImmutableArray<CommandResult> feedback)
    {
        if (state.Pending is not {} id) return true;
        var result = feedback.FirstOrDefault(r => r.CommandId == id);
        if (result == null) return false;
        var plan = state.Active!;
        state.Pending = null;
        if (result.Status == ResultStatus.Rejected)
        {
            Memory.Rejected++;
            Memory.Attempt(plan.Details.Workshop);
            Memory.Reject(plan.Key,result.ReasonCode,o.Tick,state.Settings.BlockedRetryTicks);
            if (plan.Steps[state.Step] is {Kind:ActionKind.MoveTo} move)
                Memory.Reject(Options.PathKey(move.Target),result.ReasonCode,o.Tick,state.Settings.BlockedRetryTicks);
            Clear();
            return true;
        }
        if (plan.Steps[state.Step].Kind==ActionKind.SetRecipe)
            Memory.Update("recipe:"+plan.Details.Workshop,o.Tick,0,o.Tick);
        if (++state.Step == plan.Steps.Length)
        {
            if (plan.Steps[^1] is {Kind:ActionKind.MoveTo} trip)
            {
                state.ExpectedArrival=trip.Target;
                Clear();
                return true;
            }
            if (plan.Project is {} p)
            {
                BusinessMemory.Keep(Memory.Investments,p,16);
                Memory.StrategyAt = 0;
            }
            Memory.Accepted(plan);
            if (plan.Steps[^1] is {Kind:ActionKind.SetItinerary,Route:not null} route)
                Memory.Processes.RemoveAll(p=>p.Key=="route:"+route.VehicleId);
            Memory.Failures.RemoveAll(f => f.Key == plan.Key);
            if (plan.Steps[^1].Kind==ActionKind.SetWage) Memory.WageReview=o.Tick+state.Settings.WageReviewTicks;
            Memory.Completed++;
            Clear();
        }
        return true;
    }

    public ControllerDecision Decide(ControllerObservation o, ImmutableArray<CommandResult> ownResults)
    {
        if (o.Participant.Id != Actor) throw new ArgumentException("Observation actor mismatch");
        Memory.Observe(o);
        if (!Feedback(o,ownResults)) return Wait("AwaitingValidation");
        Memory.ConfirmDelivery(o);
        if (o.Participant.Busy || o.Inventories.First(i => i.Id == o.Participant.InventoryId).Stock.Any(s => s.Reserved > 0))
            return Wait("ActiveJobOrSaleHold");
        if (state.ExpectedArrival is {} destination)
        {
            state.ExpectedArrival=null;
            if (o.Participant.Position==destination)
            {
                Memory.Completed++;
                Memory.Failures.RemoveAll(f=>f.Key==Options.PathKey(destination));
            }
            else
            {
                Memory.Cancelled++;
                Memory.Reject(Options.PathKey(destination),"InterruptedTravel",o.Tick,120);
            }
        }
        if (state.Active is {} plan)
        {
            var step = plan.Steps[state.Step];
            // Валидатор мог принять поездку, которую впоследствии прервал дорожный конфликт.
            // Проверяем результат движения и при загрузке посередине рейса.
            if (state.Step>0 && plan.Steps[state.Step-1] is {Kind:ActionKind.MoveTo} prior &&
                o.Participant.Position!=prior.Target)
            {
                Memory.Reject(Options.PathKey(prior.Target),"InterruptedTravel",o.Tick,120);
                Memory.Reject(plan.Key,"InterruptedTravel",o.Tick,120);
            }
            else if (Execution.Valid(o,step))
            {
                if (state.Step>0 && plan.Steps[state.Step-1].Kind==ActionKind.MoveTo)
                    Memory.Failures.RemoveAll(f=>f.Key==Options.PathKey(o.Participant.Position));
                return new(plan.Goal,plan.Details.Constraint,[step],PlanStep:state.Step);
            }
            else Memory.Review="ChangedConditions";
            Memory.Cancelled++;
            Memory.StrategyAt = 0;
            Clear();
        }
        if (o.Tick < state.NextDecision) return Wait("ReviewScheduled");
        state.NextDecision = o.Tick + state.Settings.DecisionIntervalTicks;
        var view = new Business(o,state.Settings,Memory);
        if (o.Tick >= Memory.StrategyAt || o.Enterprises.Length != Memory.Plants ||
            view.Lines.Any(l => l.Stalled >= view.CrisisTicks) && Memory.Strategy != "Recover")
        {
            Phase?.Invoke("strategy",true);
            Strategy.Review(view);
            Phase?.Invoke("strategy",false);
        }
        Phase?.Invoke("operations",true);
        var options = new Options(view,ResearchObserver);
        Operations.Generate(view,options);
        var (choice,scores) = options.Select(state.NextDecision);
        Phase?.Invoke("operations",false);
        if (choice.Steps.Length == 0)
        {
            bool record = choice.Details.Constraint != state.LastWait || o.Tick >= state.WaitReport;
            if (record) state.WaitReport = o.Tick + 120;
            state.LastWait = choice.Details.Constraint;
            return new("Idle",state.LastWait,[],record,Candidates:record?scores:null) { Business=record?choice.Details:null };
        }
        state.LastWait = "";
        Memory.Started(choice,view);
        if (choice.Details.Stalled>=view.CrisisTicks) Memory.Attempt(choice.Details.Workshop);
        state.Active = choice;
        return new(choice.Goal,choice.Details.Constraint,[choice.Steps[0]],Candidates:scores)
            { Business = choice.Details, InvestmentId = choice.Project == null ? null : $"{Actor.Value}-{o.Tick}" };
    }
}
