using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Agents.Algorithmic;
using Simulation.Core;

namespace Agents.Llm;

public record StrategicIntent(string Id,long Enterprise,string Goal,long Until);

public sealed partial class HybridController
{
    private static bool Strategic(ModelRequest request) => request.Trigger.StartsWith("investment:",StringComparison.Ordinal);

    private ControllerDecision DecideStrategy(ControllerObservation o, ImmutableArray<CommandResult> results,
        ControllerSessionContext context)
    {
        long tick=o.Tick;
        ControllerDecision Execute()
        {
            var decision=_baseline.Decide(o,results);
            if(_state.Intent is not {} intent)return decision;
            if(tick>=intent.Until||!o.Enterprises.Any(x=>x.Id.Value==intent.Enterprise))
            {
                _state=_state with { Intent=null };
                return decision;
            }
            if(intent.Goal!="Reserve"&&o.Enterprises.FirstOrDefault()?.Id.Value==intent.Enterprise&&
                decision.Goal==(intent.Goal=="Equipment"?"BuyStrategicEquipment":"BuyStrategicTransport") &&
                decision.Actions.Any(a=>a.Kind==ActionKind.BuyVehicle))
            {
                _state=_state with { Intent=null };
                return decision with { InvestmentId=intent.Id };
            }
            return decision;
        }

        if(_state.Slot is {} slot)
        {
            var request=slot.Request;
            var target=o.Enterprises.FirstOrDefault(e=>request.Trigger=="investment:"+e.Id.Value);
            string? rejection=slot.Interrupted ? slot.InterruptionReason ?? "SessionRestored" :
                context.SessionId!=request.SessionId||context.Epoch!=request.SessionEpoch ? "StaleSessionEpoch" :
                tick+1>request.ExpiresTick?"DecisionExpired":target==null?"EnterpriseGone":null;
            if(rejection==null&&slot.Reply==null&&_runtime.Read(request) is {} response)
                _state=_state with {Slot=slot=slot with {Status="Ready",Reply=response,ReplyObservedTick=tick}};
            if(rejection==null&&(slot.Reply==null||tick+1<request.ApplyTick))return Execute();
            string? baseline=_baseline.InvestmentPriority;
            if(!request.Options.Any(x=>x.Id==baseline))baseline=null;
            ModelIntent? parsed=null;
            if(rejection==null)
            {
                using var timing=_runtime.Metrics?.Time(true);
                if(slot.Reply!.Outcome!="Completed")rejection=slot.Reply.Outcome;
                else if(!StrictIntentParser.TryParse(slot.Reply.Text,request,out parsed,out var reason))rejection=reason;
                else if(!_baseline.InvestmentOptions(o,target!).Any(x=>x.Id==parsed!.OptionId))rejection="StaleRelevantState";
                else
                {
                    _baseline.PreferInvestment(target!.Id.Value,parsed!.OptionId,tick+320);
                    _state=_state with {Intent=new(request.DecisionId,target.Id.Value,parsed.OptionId,tick+320)};
                }
            }
            _runtime.Cancel(request);
            LastAdvisoryResult=rejection??"IntentAccepted";
            _state=_state with {Slot=null,ResolvedDecisions=_state.ResolvedDecisions+1,
                NextEligibleTick=Math.Max(_state.NextEligibleTick,tick+320)};
            var decision=Execute();
            var trace=AdvisoryTrace(slot,tick,rejection==null?"ModelResolved":"FallbackResolved",LastAdvisoryResult)
                with {Evidence=new(slot.Reply?.Outcome,slot.Reply?.Outcome=="Completed"?parsed!=null:null,
                    parsed?.OptionId,baseline,rejection==null&&baseline!=null?baseline==parsed?.OptionId:null),LatencyMilliseconds=slot.Reply?.LatencyMilliseconds};
            return decision with {Record=true,ModelTrace=trace};
        }

        var fallback=Execute();
        if(!_state.Settings.Enabled||!_runtime.Enabled||tick<_state.NextEligibleTick||
            o.Enterprises.FirstOrDefault(x=>x.CompletedBatches>0) is not {} plant)return fallback;
        var period=tick/_state.Settings.BudgetPeriodTicks;
        if(period!=_state.BudgetPeriod)_state=_state with {BudgetPeriod=period,RequestsInPeriod=0};
        if(_state.RequestsInPeriod>=_state.Settings.MaximumRequestsPerPeriod)return fallback;
        var options=_baseline.InvestmentOptions(o,plant);
        _state=_state with {NextEligibleTick=tick+40};
        if(options.Length<2||fallback.Actions.Any(a=>a.Kind==ActionKind.BuyVehicle))return fallback;
        string id=$"{context.SessionId}:model:{Actor.Value}:{_state.NextDecisionNumber}";
        using var timer=_runtime.Metrics?.Time(false);
        var config=_state.Settings;
        string prompt="Select a business investment priority for the next 320 ticks. Consider shortages, cash and sale risk. "+
            "Return JSON with exactly decisionId, actorId, observationVersion, sessionEpoch, optionId, reasonSummary. "+
            "Copy the identity, choose an optionId, keep reasonSummary short.\n"+JsonSerializer.Serialize(new
            {
                decisionId=id,actorId=Actor.Value,observationVersion=tick,sessionEpoch=context.Epoch,
                enterprise=plant.Id.Value,plant.RecipeId,plant.CompletedBatches,plant.ReasonCode,plant.Staff,
                o.Account.AvailableMinor, drivers=o.OwnLogistics.Length, equipment=o.Equipment.Select(m=>m.ReasonCode).Take(6),
                stock=o.Inventories.Where(i=>i.Id==plant.InputId||i.Id==plant.OutputId).SelectMany(i=>i.Stock).Take(12),
                options=options.Select(x=>new {x.Id,x.Reason,priceMinor=x.Utility})
            },SimulationJson.Options);
        var query=new ModelRequest(id,Actor.Value,tick,context.Epoch,tick,tick+config.ApplyDelayTicks,
            tick+Math.Max(320,config.DecisionTtlTicks),context.SessionId,"investment:"+plant.Id.Value,options,prompt,
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(prompt))));
        bool queued=_runtime.Enqueue(query);
        var opened=new DecisionSlot(query,queued?"Pending":"Ready",queued?null:new(null,"QueueFull"));
        _state=_state with {Slot=opened,NextEligibleTick=tick+Math.Max(config.MinimumIntervalTicks,320),
            NextDecisionNumber=_state.NextDecisionNumber+1,RequestsInPeriod=_state.RequestsInPeriod+1};
        return fallback with {Record=true, ModelTrace=AdvisoryTrace(opened,null,"Requested","InvestmentReview")};
    }
}
