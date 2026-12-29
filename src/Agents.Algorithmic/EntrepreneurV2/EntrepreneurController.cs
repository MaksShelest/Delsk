using System.Collections.Immutable;
using System.Text.Json;
using Simulation.Core;

namespace Agents.Algorithmic;

public static class AlgorithmPolicies
{
    public static IController Restore(ControllerCheckpoint c) => c.Kind is EntrepreneurController.Kind or EntrepreneurController.PlanningKind or EntrepreneurController.AccountingKind
        or EntrepreneurController.RecoveryKind or EntrepreneurController.EconomicKind or EntrepreneurController.RuleKind or EntrepreneurController.AdaptiveKind or EntrepreneurController.NegotiatorKind or EntrepreneurController.CommerceKind or EntrepreneurController.EnterpriseKind or EntrepreneurController.OpportunityKind or EntrepreneurController.SupplyKind or EntrepreneurController.ProductionKind or EntrepreneurController.LivingKind or EntrepreneurController.IndustrialKind or EntrepreneurController.PortfolioKind or EntrepreneurController.CityKind or EntrepreneurController.EfficiencyKind or EntrepreneurController.CooperativeKind or EntrepreneurController.BalancedKind or EntrepreneurController.StableKind or EntrepreneurController.DevelopmentKind or EntrepreneurController.StockKind or EntrepreneurController.CapacityKind
        ? EntrepreneurController.Restore(c) : AlgorithmicController.Restore(c);
}

internal sealed record Intent(string Goal, string Key, GameAction[] Steps, BusinessDecision Details, Project? Project)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long Latest { get; init; }
}
internal sealed record EntrepreneurState(ControllerSettings Settings, BusinessMemory Memory)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public StrategyClock? Clock {get;set;}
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
    public const string SupplyKind = "entrepreneur-v9-supply-115";
    public const string StockKind = "entrepreneur-v19-stock";
    public const string CapacityKind = "entrepreneur-v20-capacity";
    public const string DevelopmentKind = "entrepreneur-v18-development";
    public const string StableKind = "entrepreneur-v17-stable";
    public const string BalancedKind = "entrepreneur-v16-balance";
    public const string CooperativeKind = "entrepreneur-v15-1-cooperation";
    public const string EfficiencyKind = "entrepreneur-v15-efficiency";
    public const string CityKind = "entrepreneur-v14-city";
    public const string PortfolioKind = "entrepreneur-v13-portfolio";
    public const string IndustrialKind = "entrepreneur-v12-industrial";
    public const string LivingKind = "entrepreneur-v11-living-116";
    public const string ProductionKind = "entrepreneur-v10-production-115";
    public static bool Integrated(string? generation) => generation is "V9B" or "V9C" or "V9D" or "V9E" or "V10" or "V10Plan" or "V11" or "V12" or "V13" or "V14" or "V15" or "V15.1" or "V16" or "V17" or "V18" or "V19" or "V20";
    public const string OpportunityKind = "entrepreneur-v9-market";
    public const string EnterpriseKind = "entrepreneur-v8-enterprise";
    public const string CommerceKind = "entrepreneur-v7-commerce";
    public const string NegotiatorKind = "entrepreneur-v6-negotiator-67";
    public const string AdaptiveKind = "entrepreneur-v5-adaptive-65";
    public const string Kind = "entrepreneur-v2";
    public const string AccountingKind = "entrepreneur-v2-accounting-631";
    public const string PlanningKind = "entrepreneur-v2-planning-631";
    public const string RecoveryKind = "entrepreneur-v2-recovery-6311";
    public const string EconomicKind = "entrepreneur-v2-economic-6311";
    public const string RuleKind = "entrepreneur-v2-rule-6311";
    public static bool IsEntrepreneur(string? generation) => Integrated(generation) || generation is "V9" or "V8" or "V7" or "V6" or "V5" or "V2" or "V2C631" or "V2P631" or "V2R6311" or "V2E6311" or "V2F6311";
    private string PolicyKind => Memory.Portfolio?.CapacityReview==true ? CapacityKind : Memory.Portfolio?.StockReview==true ? StockKind : Memory.Portfolio?.Development==true ? DevelopmentKind : Memory.Portfolio?.Stable==true ? StableKind : Memory.Portfolio?.Balanced==true ? BalancedKind : Memory.Portfolio?.Cooperative==true ? CooperativeKind :
        Memory.Portfolio?.EfficiencyStage!=null ? EfficiencyKind : Memory.Portfolio?.CityStrategy!=null ? CityKind : Memory.Portfolio!=null ? PortfolioKind : Memory.Integration==8 ? IndustrialKind : Memory.Integration==7 ? LivingKind : Memory.Production!=null ? ProductionKind : Memory.Integration>0 ? SupplyKind : Memory.Economy switch
    {
        null => Kind,
        { Recovery: {} recovery } => recovery.Mode switch
        {
            "V9" => OpportunityKind, "V8" => EnterpriseKind, "V7" => CommerceKind, "V6" => NegotiatorKind, "V5" => AdaptiveKind, "V2E6311" => EconomicKind, "V2F6311" => RuleKind, _ => RecoveryKind
        },
        { Planning:true } => PlanningKind,
        _ => AccountingKind
    };
    public const int StateVersion = 1;
    private readonly EntrepreneurState state;
    internal BusinessMemory Memory => state.Memory;
    public ParticipantId Actor => new(state.Settings.ActorId);
    internal StrategyClock? Clock { get => state.Clock; set => state.Clock=value; }
    internal bool CanReview(long tick) => tick>=state.NextDecision &&
        (state.Active==null || state.Pending!=null && state.Step+1==state.Active.Steps.Length);
    internal Func<Business,StrategicOption[],int>? SelectStrategy { get; set; }
    public bool UsesEconomicPlanning => true;
    public bool UsesSaleFeedback => true;
    internal Action<string,bool>? Phase { get; set; }
    internal Action<long,string,string,string>? MarketObserver { get; set; }
    public Action<AlgorithmicController.ResearchDecision>? ResearchObserver { get; set; }

    public EntrepreneurController(ControllerSettings settings) : this(new EntrepreneurState(settings,new())) {}
    public EntrepreneurController(ControllerSettings settings,string generation,string? marketStyle=null,ForecastSettings? forecast=null) : this(settings)
    {
        if (!IsEntrepreneur(generation)) throw new ArgumentException("Unknown V2 policy");
        if (Integrated(generation))
        {
            Memory.Integration=generation switch { "V10"=>5, "V10Plan"=>6, "V11"=>7, "V12" or "V13" or "V14" or "V15" or "V15.1" or "V16" or "V17" or "V18" or "V19" or "V20"=>8, _=>generation[2]-'A' };
            if (Memory.Integration>=5) Memory.Production=new();
            if (Memory.Integration==8) Memory.Production!.Industry=new();
            if (generation is "V13" or "V14" or "V15" or "V15.1" or "V16" or "V17" or "V18" or "V19" or "V20") Memory.Portfolio=new(){ Stable=generation is "V17" or "V18" or "V19" or "V20", Development=generation is "V18" or "V19" or "V20", StockReview=generation=="V19", CapacityReview=generation=="V20", CityStrategy=generation is "V14" or "V15" or "V15.1" or "V16" or "V17" or "V18" or "V19" or "V20" ? "H" : null,
                EfficiencyStage=generation=="V16" ? "L" : generation=="V15.1" ? "K" : generation=="V15" ? "G" : null };
            generation="V9";
        }
        if (generation=="V9") Memory.Forecast=new(forecast??new());
        if (generation is "V9" or "V8") Memory.Enterprise=new();
        if (generation is "V9" or "V8" or "V7") Memory.Trade=new();
        if (generation is "V6" or "V7" or "V8" or "V9") Memory.Commerce=new();
        if (generation is "V5" or "V6" or "V7" or "V8" or "V9") Memory.Market=new(marketStyle??"standard");
        else if (marketStyle!=null) throw new ArgumentException("Торговый стиль требует V5–V9");
        if (generation!="V2") Memory.Economy=new()
        {
            Planning=generation=="V2P631",
            Recovery=generation is "V9" or "V8" or "V7" or "V6" or "V5" or "V2R6311" or "V2E6311" or "V2F6311" ? new(generation) : null
        };
    }
    private EntrepreneurController(EntrepreneurState saved)
    {
        if (saved.Settings.Reference != null) throw new ArgumentException("Reference strategy requires V1");
        AlgorithmicController.ValidateSettings(saved.Settings);
        state = saved;
    }

    public ControllerCheckpoint Capture() => new(PolicyKind,StateVersion,Actor,
        JsonSerializer.Serialize(state,SimulationJson.Options),state.Pending is {} id ? [id] : []);

    public static EntrepreneurController Restore(ControllerCheckpoint c)
    {
        if (c.Kind is not (Kind or PlanningKind or AccountingKind or RecoveryKind or EconomicKind or RuleKind or AdaptiveKind or NegotiatorKind or CommerceKind or EnterpriseKind or OpportunityKind or SupplyKind or ProductionKind or LivingKind or IndustrialKind or PortfolioKind or CityKind or EfficiencyKind or CooperativeKind or BalancedKind or StableKind or DevelopmentKind or StockKind or CapacityKind) || c.Version != StateVersion) throw new CheckpointException("UnknownControllerVersion");
        try
        {
            var s = JsonSerializer.Deserialize<EntrepreneurState>(c.StateJson,SimulationJson.Options)
                ?? throw new CheckpointException("EmptyControllerState");
            if (s.Settings.ActorId != c.Actor.Value || s.Step < 0 ||
                (s.Active == null ? s.Step != 0 || s.Pending != null && s.Memory.Commerce?.SideAction==null :
                    s.Step >= s.Active.Steps.Length || s.Active.Steps.Length > 24) ||
                !c.PendingCommandIds.SequenceEqual(s.Pending == null ? Array.Empty<string>() : [s.Pending]) ||
                s.Memory.Processes.Count > BusinessMemory.Limit || s.Memory.Sales.Count > BusinessMemory.Limit ||
                s.Memory.History.Count > BusinessMemory.Limit || s.Memory.Supplies.Count > BusinessMemory.Limit ||
                s.Memory.Failures.Count > 32 || s.Memory.Investments.Count > 16 || s.Memory.Proposals.Count > 32)
                throw new CheckpointException("InvalidControllerState");
            var controller=new EntrepreneurController(s);
            if (s.Memory.Portfolio is {} portfolio && (s.Memory.Integration!=8 || !portfolio.Valid()) ||
                s.Memory.Integration is <0 or >8 || (s.Memory.Integration>=5)!=(s.Memory.Production!=null) ||
                (s.Memory.Integration==8)!=(s.Memory.Production?.Industry!=null) || s.Memory.Production?.Valid()==false || s.Memory.Integration>0 && s.Memory.Economy?.Recovery?.Mode!="V9" ||
                controller.PolicyKind!=c.Kind || (s.Memory.Market!=null)!=(c.Kind is AdaptiveKind or NegotiatorKind or CommerceKind or EnterpriseKind or OpportunityKind or SupplyKind or ProductionKind or LivingKind or IndustrialKind or PortfolioKind or CityKind or EfficiencyKind or CooperativeKind or BalancedKind or StableKind or DevelopmentKind or StockKind or CapacityKind) ||
                (s.Memory.Commerce!=null)!=(c.Kind is NegotiatorKind or CommerceKind or EnterpriseKind or OpportunityKind or SupplyKind or ProductionKind or LivingKind or IndustrialKind or PortfolioKind or CityKind or EfficiencyKind or CooperativeKind or BalancedKind or StableKind or DevelopmentKind or StockKind or CapacityKind) ||
                (s.Memory.Trade!=null)!=(c.Kind is CommerceKind or EnterpriseKind or OpportunityKind or SupplyKind or ProductionKind or LivingKind or IndustrialKind or PortfolioKind or CityKind or EfficiencyKind or CooperativeKind or BalancedKind or StableKind or DevelopmentKind or StockKind or CapacityKind) || s.Memory.Trade?.Valid()==false ||
                (s.Memory.Enterprise!=null)!=(c.Kind is EnterpriseKind or OpportunityKind or SupplyKind or ProductionKind or LivingKind or IndustrialKind or PortfolioKind or CityKind or EfficiencyKind or CooperativeKind or BalancedKind or StableKind or DevelopmentKind or StockKind or CapacityKind) || s.Memory.Enterprise?.Valid()==false ||
                (s.Memory.Forecast!=null)!=(c.Kind is OpportunityKind or SupplyKind or ProductionKind or LivingKind or IndustrialKind or PortfolioKind or CityKind or EfficiencyKind or CooperativeKind or BalancedKind or StableKind or DevelopmentKind or StockKind or CapacityKind) || s.Memory.Forecast?.Valid()==false ||
                s.Memory.Market?.Companion!=null && c.Kind is not (EnterpriseKind or OpportunityKind or SupplyKind or ProductionKind or LivingKind or IndustrialKind or PortfolioKind or CityKind or EfficiencyKind or CooperativeKind or BalancedKind or StableKind or DevelopmentKind or StockKind or CapacityKind) ||
                s.Memory.Trade?.Route is {} route && (s.Active!=null || route.Submitted &&
                    (s.Memory.Commerce?.SideAction==null || route.Position>=route.Stops.Length)) ||
                s.Memory.Commerce is {} book && (!book.Valid() || book.SideAction!=null && s.Pending==null) ||
                s.Memory.Market?.Valid()==false || s.Memory.Economy?.Valid()==false ||
                s.Memory.Investments.Any(p=>(p.Evidence!=null)!=(s.Memory.Economy!=null) ||
                    p.Evidence?.PriorVehicles is {} ids && (s.Memory.Portfolio==null || ids.Length>4096 ||
                        ids.Any(id=>id<=0) || ids.Distinct().Count()!=ids.Length)) ||
                s.Active?.Project is {} active && (active.Evidence!=null)!=(s.Memory.Economy!=null))
                throw new CheckpointException("InvalidControllerState");
            return controller;
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or NullReferenceException)
        { throw new CheckpointException("InvalidControllerState",ex); }
    }

    public void CommandSubmitted(string commandId)
    {
        if (state.Active == null && Memory.Commerce?.SideAction==null || state.Pending != null) throw new InvalidOperationException("Unexpected controller submission");
        state.Pending = commandId;
        if (Memory.Commerce?.SideAction!=null) return;
        if (state.Active!.Project?.Evidence is {} log && state.Step==state.Active.Steps.Length-1)
            log.Submitted=Memory.ReceiptTick;
    }

    private void Clear() { state.Pending = null; state.Active = null; state.Step = 0; }
    private static ControllerDecision Wait(string why) => new("Idle",why,[],false);

    private bool Feedback(ControllerObservation o, ImmutableArray<CommandResult> feedback)
    {
        if (state.Pending is not {} id) return true;
        var result = feedback.FirstOrDefault(r => r.CommandId == id);
        if (result == null) return false;
        state.Pending = null;
        if (Memory.Enterprise is {} operations && result.Status==ResultStatus.Rejected)
        {
            var a=Memory.Commerce?.SideAction??state.Active!.Steps[state.Step];
            if (a.Kind==ActionKind.MoveTo)
            {
                operations.Stats.Navigation++;
                if (Memory.Failures.Any(f=>f.Key==Options.PathKey(a.Target))) operations.Stats.Repeated++;
                operations.Note(o.Tick,"Path",a.ItemId,0,operations.Since,result.ReasonCode);
                if (Memory.Commerce?.SideAction!=null && Memory.Trade?.Route==null)
                    Memory.Reject(Options.PathKey(a.Target),result.ReasonCode,o.Tick,state.Settings.BlockedRetryTicks);
            }
        }
        if (Memory.Commerce is {SideAction:not null} book)
        {
            Memory.Trade?.Route?.Feedback(o,Memory,book.SideAction,result,state.Settings);
            book.Acknowledge(o,result);
            return true;
        }
        var plan = state.Active!;
        if (result.Status==ResultStatus.Accepted && Memory.Portfolio is {Development:true} portfolio &&
            plan.Steps[state.Step] is {Kind:ActionKind.SetSupplyPolicy,Mandate:not null} order)
        {
            var bookIds=portfolio.Mandates??=[];
            if (bookIds.Count<64 || bookIds.ContainsKey(order.Enterprise.Value))
                bookIds[order.Enterprise.Value]=id;
        }
        Memory.Market?.Feedback(o,plan,state.Step,result.Status!=ResultStatus.Rejected);
        if (result.Status == ResultStatus.Rejected)
        {
            Memory.Economy?.Stats.Finish(o.Tick,result.ReasonCode);
            Memory.Rejected++;
            Memory.Attempt(plan.Details.Workshop);
            if (plan.Goal is "AcceptWholesale" or "DispatchPurchase" or "WholesalePickup" or "OfferWholesale")
                Memory.Production?.Note(result.ReasonCode switch
                {
                    "NotAvailable" or "LotUnavailable"=>"ExecutionStock",
                    "NotEnoughMoney" or "InsufficientFunds"=>"ExecutionMoney",
                    "NoPath" or "NoSafeVehiclePath" or "VehicleBusy"=>"ExecutionTransport",
                    _=>"ExecutionPlanning"
                });
            Memory.Reject(Supply.RetryKey(Memory,plan),result.ReasonCode,o.Tick,state.Settings.BlockedRetryTicks);
            if (plan.Steps[state.Step] is {Kind:ActionKind.MoveTo} move)
                Memory.Reject(Options.PathKey(move.Target),result.ReasonCode,o.Tick,state.Settings.BlockedRetryTicks);
            Clear();
            return true;
        }
        if (plan.Goal=="StockAhead" && state.Step==plan.Steps.Length-1 && Memory.Trade is {} m)
            m.Track(plan.Details.Item,o.Tick).Refilled=o.Tick;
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
                if (p.Evidence is {} log)
                {
                    log.Accepted=o.Tick;
                    p=p with { Requested=log.Submitted };
                }
                BusinessMemory.Keep(Memory.Investments,p,16);
                Memory.StrategyAt = 0;
            }
            if (Memory.Economy?.Stats is {Active:not null} tracking) tracking.Accepted=true;
            Memory.Accepted(plan);
            if (plan.Steps[^1] is {Kind:ActionKind.SetItinerary,Route:not null} route)
                Memory.Processes.RemoveAll(p=>p.Key=="route:"+route.VehicleId);
            Memory.Failures.RemoveAll(f => f.Key == Supply.RetryKey(Memory,plan));
            if (plan.Steps[^1].Kind==ActionKind.SetWage) Memory.WageReview=o.Tick+state.Settings.WageReviewTicks;
            Memory.Completed++;
            Clear();
        }
        return true;
    }

    // Условие могло измениться в дороге. Подписанный договор получает
    // приоритет перед старым намерением выставить тот же груз на полке.
    private void ProtectOrder(ControllerObservation o,TradeMemory memory)
    {
        if (state.Active is not {} plan || o.Participant.Busy ||
            plan.Steps[state.Step] is not {Kind:ActionKind.Transfer} action ||
            action.Source!=o.Participant.InventoryId ||
            !o.OwnDeliveryContracts.Any(x=>x.Supplier==Actor && x.ClosedTick==null &&
                x.ItemId==action.ItemId && x.UnprovidedQuantity>0) ||
            !o.Buildings.Any(x=>x.Kind==BuildingKind.Shop && x.InputId==action.Destination)) return;
        var bag=o.Inventories.First(x=>x.Id==action.Source);
        long due=o.OwnDeliveryContracts.Where(d=>d.Supplier==Actor && d.ClosedTick==null &&
            d.ItemId==action.ItemId).Sum(d=>d.UnprovidedQuantity);
        if (Business.Free(bag,action.ItemId)>=due+action.Quantity) return;
        memory.Example(o.Tick,"ProtectOrder",action.ItemId,due,action.Quantity);
        memory.Stats.Replanned++;
        Memory.Cancelled++;
        Memory.Economy?.Stats.Finish(o.Tick,"CommittedCargo");
        if (Memory.Market?.Active is {Stocked:0} trial && trial.Item==action.ItemId)
        {
            Memory.Market.Active=null;
            Memory.Market.Stats.Interrupted++;
        }
        Clear();
    }

    public ControllerDecision Decide(ControllerObservation o, ImmutableArray<CommandResult> ownResults)
    {
        if (o.Participant.Id != Actor) throw new ArgumentException("Observation actor mismatch");
        Memory.Portfolio?.Observe(o,state);
        Memory.Observe(o);
        if (!Feedback(o,ownResults)) return Wait("AwaitingValidation");
        Memory.ConfirmDelivery(o);
        Memory.Enterprise?.Observe(o,Memory);
        if (Memory.Forecast is {} forecast && o.Retail is {ConsumerSignals.IsDefaultOrEmpty:false} publicMarket &&
            forecast.Through != publicMarket.ConsumerSignals[0].ThroughTick)
        {
            Phase?.Invoke("forecast",true);
            forecast.Observe(publicMarket);
            Phase?.Invoke("forecast",false);
        }
        if (Memory.Commerce is {} book && (o.Retail is {Cards.IsDefault:false} || Memory.Integration>0 && o.Retail?.Supply!=null))
        {
            book.Observe(o);
            Memory.Trade?.Observe(o,Memory.Market!.Window);
            if (Memory.Trade is {} orders) ProtectOrder(o,orders);
            if (Memory.Trade is {} trade && !o.Participant.Busy && state.Active==null &&
                !o.Inventories.First(x=>x.Id==o.Participant.InventoryId).Stock.Any(s=>s.Reserved>0 &&
                    !o.OwnDeliveryContracts.Any(d=>d.Supplier==Actor && d.Packed>0 && d.ItemId==s.ItemId)))
            {
                if (trade.Route is {} route && route.Next(o,Memory,state.Settings) is {} next)
                {
                    book.SideAction=next;
                    return new("CombinedTrip",route.Purpose,[next]);
                }
            }
            if (o.Retail!.Supply==null && Broker.Next(o,state.Settings,Memory,state.Active!=null || Memory.Trade?.Route!=null,state.Active,state.Step) is {} action)
            {
                book.SideAction=action;
                return new(action.Kind.ToString(),action.TradeReason.ToString(),[action]);
            }
            if (state.Active==null && (Memory.Trade?.Route!=null || o.OwnDeliveryContracts.Any(d=>d.Supplier==Actor && d.ClosedTick==null &&
                    (d.Packed>0 || Memory.Trade?.NextDispatch>o.Tick || o.Enterprises.Any(e=>!e.Workshops.IsDefault && e.Workshops.Any(w=>w.BatchId>0 &&
                        o.Map.Recipes.Any(r=>r.Id==w.RecipeId && r.OutputItem==d.ItemId))))) ||
                o.Negotiations.Any(n=>n.Status==NegotiationStatus.Proposed && n.Current.Terms.Seller==Actor &&
                    n.Current.ProposedBy==Actor && o.Tick-n.Current.Tick<=2*state.Settings.DecisionIntervalTicks)))
                return Wait("PreparingDelivery");
        }
        if (o.Participant.Busy || o.Inventories.First(i => i.Id == o.Participant.InventoryId).Stock.Any(s => s.Reserved > 0))
            return Wait("ActiveJobOrSaleHold");
        var stats=Memory.Economy?.Stats;
        if (stats is { Accepted:true, Active:{} active })
        {
            if (active.Goal=="P3")
            {
                var line=o.Enterprises.FirstOrDefault(e=>e.Id.Value==active.Plant)?.Workshops.FirstOrDefault(x=>x.Id==active.Workshop);
                if (line is {BatchId:>0,Enabled:true} && o.Tick-active.Started<active.ETA &&
                    stats.ValidStep(o,new(ActionKind.MoveTo),state.Settings.CashReserveMinor)) return Wait("BatchDue");
                if (line==null || line.BatchId>0) stats.Finish(o.Tick,"BatchDelayed");
            }
            stats.Finish(o.Tick,active.Supply && !Memory.Supplies.Any(x=>x.Plant==active.Plant && x.Delivered==o.Tick)
                ? "UnconfirmedDelivery" : null);
        }
        if (state.ExpectedArrival is {} destination)
        {
            state.ExpectedArrival=null;
            stats?.Finish(o.Tick,o.Participant.Position==destination?null:"InterruptedTravel");
            if (o.Participant.Position==destination)
            {
                Memory.Completed++;
                Memory.Failures.RemoveAll(f=>f.Key==Options.PathKey(destination));
            }
            else
            {
                Memory.Cancelled++;
                Memory.Interruption?.Invoke(o.Tick,Actor.Value,"InterruptedTravel");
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
                if (plan.Goal is "AcceptWholesale" or "DispatchPurchase" or "WholesalePickup" or "OfferWholesale")
                    Memory.Production?.Note("ExecutionTransport");
                Memory.Reject(Supply.RetryKey(Memory,plan),"InterruptedTravel",o.Tick,120);
            }
            else if (Execution.Valid(o,step) && (stats?.ValidStep(o,step,state.Settings.CashReserveMinor)??true))
            {
                if (state.Step>0 && plan.Steps[state.Step-1].Kind==ActionKind.MoveTo)
                    Memory.Failures.RemoveAll(f=>f.Key==Options.PathKey(o.Participant.Position));
                if (stats?.Active!=null) stats.Continued++;
                return new(plan.Goal,plan.Details.Constraint,[step],PlanStep:state.Step);
            }
            else Memory.Review="ChangedConditions";
            Memory.Interruption?.Invoke(o.Tick,Actor.Value,state.Step>0 &&
                plan.Steps[state.Step-1] is {Kind:ActionKind.MoveTo} last &&
                o.Participant.Position!=last.Target ? "InterruptedTravel" : "ChangedConditions");
            stats?.Finish(o.Tick,"ChangedConditions");
            Memory.Cancelled++;
            Memory.StrategyAt = 0;
            Clear();
        }
        if (o.Tick < state.NextDecision) return Wait("ReviewScheduled");
        state.NextDecision = o.Tick + state.Settings.DecisionIntervalTicks;
        var view = new Business(o,state.Settings,Memory);
        Memory.Economy?.Sample(view);
        Memory.Enterprise?.Begin(view);
        if (o.Tick >= Memory.StrategyAt || o.Enterprises.Length != Memory.Plants ||
            view.Lines.Any(l => l.Stalled >= view.CrisisTicks) && Memory.Strategy != "Recover")
        {
            Phase?.Invoke("strategy",true);
            Strategy.Review(view);
            Phase?.Invoke("strategy",false);
        }
        Phase?.Invoke("operations",true);
        var options = new Options(view,ResearchObserver) {Measure=Phase, MarketObserver=MarketObserver};
        Operations.Generate(view,options);
        var (choice,scores) = options.Select(state.NextDecision,SelectStrategy);
        Memory.Portfolio?.Selected(view,choice);
        Phase?.Invoke("operations",false);
        if (choice.Steps.Length == 0)
        {
            bool record = choice.Goal=="WaitForBatch" || choice.Details.Constraint != state.LastWait || o.Tick >= state.WaitReport;
            if (record) state.WaitReport = o.Tick + 120;
            state.LastWait = choice.Details.Constraint;
            return new("Idle",state.LastWait,[],record,Candidates:record?scores:null) { Business=record?choice.Details:null };
        }
        state.LastWait = "";
        if (choice.Steps[0] is {Kind:ActionKind.ProposeTrade,Terms:{} offer})
        {
            Memory.Commerce!.Requested(view,offer,choice.Details,choice.Latest);
            Memory.Commerce.SideAction=choice.Steps[0];
            return new(choice.Goal,choice.Details.Constraint,[choice.Steps[0]],Candidates:scores) {Business=choice.Details};
        }
        if (Memory.Enterprise is {} enterprise)
        {
            if (choice.Goal=="CollectPaid")
            {
                enterprise.PickupDelay="Collecting";
                enterprise.Note(o.Tick,"Collect",choice.Details.Item,choice.Steps[^1].Quantity,enterprise.Stats.Oldest);
            }
            if (choice.Goal=="OwnSupply") enterprise.Stats.OwnLoads++;
            if (choice.Details.Constraint=="Buffer") enterprise.Stats.Early++;
            if (choice.Goal is "OwnSupply" or "DeliverInput" or "Harvest")
                enterprise.Note(o.Tick,choice.Details.Constraint=="Buffer"?"Ahead":choice.Goal,
                    choice.Details.Item,choice.Steps[^1].Quantity,choice.Details.Duration,choice.Details.Constraint);
        }
        Memory.Market?.Selected(view,choice);
        if (Memory.Enterprise is {} retail)
        {
            if (choice.Goal=="Trial")
            {
                var old=retail.Evidence.Find(x=>x.Item==choice.Details.Item);
                if (old!=null)
                {
                    retail.Stats.Retested++;
                    if (choice.Details.Constraint=="NewPrice") retail.Stats.ChangedPrice++;
                    else if (choice.Details.Constraint=="Recheck") retail.Stats.Unchanged++;
                    else retail.Stats.NewEvidence++;
                    old.Buyer=Memory.Trade!.Find(old.Item)?.LastBuyer??0;
                }
                retail.Note(o.Tick,"Trial",choice.Details.Item,choice.Steps[^1].Quantity,0,choice.Details.Constraint);
            }
            if (choice.Details.Constraint=="Rotate") retail.Stats.Rotations++;
            choice=Assortment.Pair(view,choice,options.Candidates);
        }
        if (choice.Goal is "AcceptWholesale" or "DispatchPurchase" or "WholesalePickup" or "OfferWholesale" or "RequestWholesale")
            Memory.Production?.Note(choice.Goal);
        Memory.Started(choice,view);
        if (choice.Details.Stalled>=view.CrisisTicks) Memory.Attempt(choice.Details.Workshop);
        if ((Memory.Integration!=1 || o.Retail?.Supply==null) && Memory.Trade is {} commerce && Routing.Combine(view,choice,options.Candidates) is {} trip)
        {
            commerce.Route=trip;
            if (trip.Next(o,Memory,state.Settings) is {} first)
            {
                Memory.Commerce!.SideAction=first;
                return new(choice.Goal,choice.Details.Constraint,[first],Candidates:scores) {Business=choice.Details};
            }
        }
        if (view.Portfolio?.ReviewMobility==true) choice=PersonalTransport.Plan(view,choice);
        state.Active = choice;
        return new(choice.Goal,choice.Details.Constraint,[choice.Steps[0]],Candidates:scores)
            { Business = choice.Details, InvestmentId = choice.Project == null ? null : $"{Actor.Value}-{o.Tick}" };
    }
}
