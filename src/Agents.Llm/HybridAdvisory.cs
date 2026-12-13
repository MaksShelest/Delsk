using System.Collections.Immutable;
using System.Text;
using Agents.Algorithmic;
using Simulation.Core;

namespace Agents.Llm;

public sealed partial class HybridController
{
    private PolicyOption? _advisory;
    private int _advisoryFailures;
    public string AdvisoryStatus => !_state.Settings.Enabled ? "Disabled" :
        _state.Slot is { } slot ? slot.Reply is null ? "Pending" : "Ready" : LastAdvisoryResult ?? "Idle";
    private string? LastAdvisoryResult { get; set; }

    public void RetryAdvisoryConnection()
    {
        _advisoryFailures = 0;
        _state = _state with { NextEligibleTick = 0, LastTrigger = "" };
        LastAdvisoryResult = null;
    }

    private ControllerDecision DecideAdvisory(ControllerObservation observation, ImmutableArray<CommandResult> ownResults,
        ControllerSessionContext context)
    {
        long tick = observation.Tick;
        if (_state.Slot is { } slot)
        {
            string? rejection = slot.Interrupted ? slot.InterruptionReason ?? "SessionRestored" :
                slot.Request.SessionEpoch != context.Epoch || slot.Request.SessionId != context.SessionId ? "StaleSessionEpoch" : null;
            bool justObserved = false;
            if (rejection is null && slot.Reply is null && _runtime.Read(slot.Request) is { } reply)
            {
                _state = _state with { Slot = slot = slot with { Status = "Ready", Reply = reply, ReplyObservedTick = tick } };
                justObserved = true;
            }
            if (rejection is null && slot.Reply is { } received && _advisory is null)
            {
                using var validation = _runtime.Metrics?.Time(true);
                if (received.Outcome != "Completed") rejection = received.Outcome;
                else if (StrictIntentParser.TryParse(received.Text, slot.Request, out var intent, out var reason))
                    _advisory = slot.Request.Options.Single(option => option.Id == intent!.OptionId);
                else rejection = reason;
                if (rejection is not (null or "DecisionExpired"))
                {
                    _advisoryFailures = Math.Min(4, _advisoryFailures + 1);
                    _state = _state with { LastTrigger = "", NextEligibleTick = tick +
                        _state.Settings.MinimumIntervalTicks * (1L << _advisoryFailures) };
                }
            }
            if (rejection is null && tick + 1 > slot.Request.ExpiresTick) rejection = "DecisionExpired";
            bool eligible = rejection is null && tick + 1 >= slot.Request.ApplyTick;
            var decision = _baseline.Decide(observation, ownResults, eligible ? _advisory : null, out bool considered);
            var evidence = new ModelDecisionEvidence(slot.Reply?.Outcome,
                slot.Reply?.Outcome == "Completed" ? _advisory is not null : null, _advisory?.Id, null, null);
            if (!considered && rejection is null)
                return justObserved ? decision with { Record = true, ModelTrace =
                    AdvisoryTrace(slot, null, "ReplyObserved", "AwaitingSafeBoundary") with { Evidence = evidence } } : decision;

            bool applied = considered && decision.Reason == "ModelChoice";
            LastAdvisoryResult = applied ? "Accepted" : rejection ?? "StaleRelevantState";
            if (considered) _advisoryFailures = 0;
            _runtime.Cancel(slot.Request);
            _advisory = null;
            _state = _state with { Slot = null, ResolvedDecisions = checked(_state.ResolvedDecisions + 1) };
            return decision with { Record = true, ModelTrace = AdvisoryTrace(slot, tick,
                applied ? "ModelResolved" : "FallbackResolved", LastAdvisoryResult) with { Evidence = evidence } };
        }

        var fallback = _baseline.Decide(observation, ownResults);
        if (!_state.Settings.Enabled || !_runtime.Enabled || tick < _state.NextEligibleTick) return fallback;
        bool arriving = observation.Participant.ArrivalTick is long arrival && arrival > tick && arrival - tick <= 60 &&
            observation.Participant.Destination.HasValue;
        if (!arriving && (observation.Participant.Busy || fallback.Actions.IsEmpty)) return fallback;

        long period = tick / _state.Settings.BudgetPeriodTicks;
        if (period != _state.BudgetPeriod) _state = _state with { BudgetPeriod = period, RequestsInPeriod = 0 };
        if (_state.RequestsInPeriod >= _state.Settings.MaximumRequestsPerPeriod) return fallback;
        string trigger = arriving ? $"arrival:{observation.Participant.ArrivalTick}:{fallback.Goal}" :
            $"{fallback.Goal}:{fallback.Actions[0].Kind}:{observation.Participant.Position}";
        if (trigger == _state.LastTrigger) return fallback;
        _state = _state with { NextEligibleTick = tick + _state.Settings.MinimumIntervalTicks, LastTrigger = trigger };

        // Предпросмотр точки прибытия меняет только позицию в копии наблюдения.
        // Команды из этого предположения повторно подбираются по реальному состоянию.
        var preview = arriving ? observation with { Participant = observation.Participant with
        {
            Position = observation.Participant.Destination!.Value, Busy = false, Destination = null, ArrivalTick = null
        } } : observation;
        var options = _baseline.AdvisoryOptions(preview);
        if (options.IsEmpty) return fallback;
        string id = $"{context.SessionId}:model:{Actor.Value}:{_state.NextDecisionNumber}";
        using var promptTiming = _runtime.Metrics?.Time(false);
        var request = ModelPrompt.BuildAdvisory(observation, options, id, context, _state.Settings, trigger, fallback.Goal);
        if (Encoding.UTF8.GetByteCount(request.Prompt) > 16 * 1024) return fallback;
        bool queued = _runtime.Enqueue(request);
        var opened = new DecisionSlot(request, queued ? "Pending" : "Ready", queued ? null : new(null, "QueueFull"));
        _state = _state with { Slot = opened, NextDecisionNumber = checked(_state.NextDecisionNumber + 1),
            RequestsInPeriod = _state.RequestsInPeriod + 1 };
        return fallback with { Record = true, ModelTrace = AdvisoryTrace(opened, null, "Requested", "AdvisoryRequested") };
    }

    private static ModelDecisionTrace AdvisoryTrace(DecisionSlot slot, long? tick, string resolution, string reason) =>
        Trace(slot.Request, resolution, reason, slot.Reply) with
        {
            LatencyMilliseconds = slot.Reply?.QueueMilliseconds is null ? null : slot.Reply.LatencyMilliseconds,
            AdviceTiming = new(slot.ReplyObservedTick, tick, Encoding.UTF8.GetByteCount(slot.Request.Prompt),
                slot.Reply?.QueueMilliseconds, slot.Reply?.ServerTiming?.PromptMilliseconds,
                slot.Reply?.ServerTiming?.GenerationMilliseconds, slot.Reply?.ServerTiming?.LoadMilliseconds)
        };
}
