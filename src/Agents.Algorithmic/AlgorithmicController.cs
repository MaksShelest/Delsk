using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Simulation.Core;

[assembly: InternalsVisibleTo("Simulation.Tests")]
[assembly: InternalsVisibleTo("Research.Runner")]

namespace Agents.Algorithmic;

/// <summary>Bounded utility selection and sequential plan executor, using only the allowlist.</summary>
public sealed partial class AlgorithmicController
{
    public sealed record ResearchDecision(long Tick, long Actor, string Stage, string Goal, string Reason,
        long? Score = null, int? Steps = null, long? Building = null, long? Actual = null,
        long? Required = null, string? FirstAction = null, StrategyAssessment? Forecast = null);

    public Action<ResearchDecision>? ResearchObserver { get; set; }
    internal sealed record Candidate(string Goal, string Reason, long Score, PlanStep[] Steps,StrategyAssessment? Assessment=null);

    private void ObserveCandidate(long tick, string stage, Candidate candidate, string reason) =>
        ResearchObserver?.Invoke(new(tick,Actor.Value,stage,candidate.Goal,reason,candidate.Score,candidate.Steps.Length,
            FirstAction:candidate.Steps.FirstOrDefault()?.Action.Kind.ToString(),Forecast:candidate.Assessment));
    public ControllerDecision Decide(ControllerObservation o, ImmutableArray<CommandResult> ownResults) =>
        Decide(o, ownResults, null, out _);

    public ControllerDecision Decide(ControllerObservation o, ImmutableArray<CommandResult> ownResults,
        PolicyOption? advisory, out bool considered)
    {
        considered = false;
        if (o.Participant.Id != Actor) throw new ArgumentException("Observation actor mismatch");
        if(UsesEconomicPlanning&&_state.EconomyMemory is {ConstructionIndustry.Length:>0} memory&&o.Buildings.Any(b=>b.TypeId==memory.ConstructionIndustry))
            _state=_state with{EconomyMemory=memory with{ConstructionIndustry=""}};
        bool completed = false;
        if (_state.PendingCommandId is { } pending)
        {
            var result = ownResults.FirstOrDefault(r => r.CommandId == pending);
            if (result is null) return Wait("AwaitingValidation");
            if (result.Status == ResultStatus.Rejected)
            {
                var failed = _state.Plan[_state.NextStep].Action;
                RememberEconomicFailure(failed,o.Tick,result.ReasonCode);
                if(Automates(o))
                {
                    var review=_state.Review ?? new();
                    if(failed.Kind==ActionKind.MoveTo && result.ReasonCode=="NoSafeVehiclePath")
                        review=review with { FailedSite=failed.Target,AvoidUntil=o.Tick+600 };
                    if(failed.Kind==ActionKind.SetItinerary)review=review with {RetryRoute=o.Tick+120};
                    _state=_state with { Review=review };
                }
                if(failed.Kind==ActionKind.SignSupport && result.ReasonCode=="NotAvailable")
                    _state = _state with {FailedSupport=[.._state.FailedSupport.Where(id=>id!=failed.SupportProposalId),failed.SupportProposalId]};
                bool lostProvincialParcel = failed.Kind == ActionKind.BuyPlot && NeedsProvincialParcel(o) &&
                    result.ReasonCode is "ParcelOccupied" or "ParcelReserved";
                _state = _state with { PendingCommandId = null, Plan = [], NextStep = 0,
                    BlockedGoal = failed.Kind==ActionKind.SignSupport || lostProvincialParcel ? "" : _state.Goal,
                    BlockedUntilTick = checked(o.Tick + _state.Settings.BlockedRetryTicks),
                    Rejections = _state.Rejections + 1, Reason = result.ReasonCode, NextDecisionTick = o.Tick };
            }
            else
            {
                var action = _state.Plan[_state.NextStep].Action;
                RememberEconomicSuccess(action);
                if (action.Kind == ActionKind.RaiseBid)
                    _state = _state with { BidReviews = [.. _state.BidReviews.Where(r => r.OfferId != action.MarketOfferId), new(action.MarketOfferId, action.MarketRound)] };
                _state = _state with { PendingCommandId = null, NextStep = _state.NextStep + 1 };
                completed = _state.NextStep == _state.Plan.Length;
            }
        }
        if(_state.PendingCommandId is null && _state.NextStep>=_state.Plan.Length && _state.SuspendedPlan.Length>0)
            _state = _state with {Plan=_state.SuspendedPlan,NextStep=_state.SuspendedNextStep,Goal=_state.SuspendedGoal,Reason=_state.SuspendedReason,
                SuspendedPlan=[],SuspendedNextStep=0,SuspendedGoal="",SuspendedReason=""};
        _state = _state with {FailedSupport=_state.FailedSupport.Where(id=>o.Support.Proposals.Any(p=>p.Id==id && p.Election==o.Elections.NextElectionId)).ToArray()};
        _state = _state with { BidReviews = _state.BidReviews.Where(r => o.MarketOffers.Any(m => m.Id == r.OfferId && m.Status != MarketOfferStatus.Closed)).ToArray() };
        // Preserve the remainder while a remote decision runs; then restore and revalidate it.
        // The physical job itself keeps advancing in the core.
        if(Automates(o))ReviewBusiness(o);
        var remote = RemoteCandidates(o).Concat(RetailRemote(o)).Where(c => Feasible(c,o)).ToArray();
        if (remote.Length > 0) {
            if(_state.NextStep<_state.Plan.Length)
                _state=_state with {SuspendedPlan=_state.Plan,SuspendedNextStep=_state.NextStep,SuspendedGoal=_state.Goal,SuspendedReason=_state.Reason};
            return Choose(o,remote);
        }
        var service=ServiceExecutionDecision(o);
        if(service is not null)return service;
        if (o.Participant.Busy || Carrier(o).Stock.Any(s => s.Reserved > 0)) return Wait("ActiveJobOrSaleHold");
        if (o.Tick >= _state.NextDecisionTick && ClearFreightStop(o) is {} clearance)
            return Choose(o,[clearance]);
        if (o.Economics?.EnterpriseSupply is { } supply && o.ProvincialProgram is not null &&
            (!HasObligations(o) || supply is { IndustrialPlanning:true,UseLegacyInvestment:false } && FulfilledByDriver(o)) &&
            advisory is null && _state.Settings.Reference is null)
            return RunEnterprise(o,supply,completed);
        if (!PlanRelevant(o) || (HasObligations(o) && !ObligationGoal(_state.Goal)))
            _state = _state with { Plan = [], NextStep = 0, NextDecisionTick = o.Tick };
        if(WaitForPublicDemand(o))return Wait("AwaitingPublicDemandAtExchange");
        if (_state.NextStep < _state.Plan.Length)
            return new(_state.Goal, _state.Reason, [_state.Plan[_state.NextStep].Action],PlanStep:_state.NextStep);
        if (!completed && o.Tick < _state.NextDecisionTick) return Wait("DecisionInterval");
        var candidates = DecisionCandidates(o);
        if (advisory is not null && CanOfferAdvisory(o))
        {
            considered = true;
            // Совет выбирает цель. Команды, маршрут и условия берутся из текущих допустимых кандидатов.
            var live = candidates.Where(c => c.Goal == advisory.Goal && c.Reason == advisory.Reason)
                .OrderByDescending(c => c.Score).FirstOrDefault();
            if (live is not null) return AdoptModelPlan(o, live.Goal, live.Reason, live.Steps.Select(s => s.Action).ToImmutableArray());
        }
        return Choose(o, candidates);
    }
    private Candidate[] DecisionCandidates(ControllerObservation o) => EvaluateCandidates(o, updateInvestment: true);

    private Candidate[] EvaluateCandidates(ControllerObservation o, bool updateInvestment) => StrategicCandidates(o,Candidates(o).Concat(RetailRemote(o)).Concat(CitySaleCandidates(o)).Concat(WageCandidates(o)).Concat(ContractCandidates(o)).Concat(MarketCandidates(o))
            .Concat(EconomicCandidates(o)).Concat(ContinuousProductionCandidates(o)).Concat(UsesStrategicMedium ? [] : EconomicExtraction(o)).Concat(UsesStrategicMedium ? [] : MobileEquipmentTransport(o)).Concat(UsesStrategicMedium ? StrategicEquipmentOperation(o) : MobileEquipmentOperation(o)).Concat(RoadCandidates(o)).Concat(ProductionContentCandidates(o)).Concat(DevelopmentCandidates(o)).Concat(InvestmentCandidates(o, updateInvestment)).Concat(LogisticsCandidates(o)).Concat(WorkshopCandidates(o)).Concat(RecipeCandidates(o)).Concat(PoliticalCandidates(o)).Concat(NegotiationCandidates(o)).Concat(NegotiationResponses(o))
            .Select(c => ResearchScore(c,o))
            .Where(c => CandidateAllowed(c,o))
            .Select(c => HasObligations(o) && c.Goal is "SupplyProduction" or "ResumeProduction" or "AdjustWage"
                ? c with { Score = c.Score + 300000 } : c).ToArray());
    private bool CandidateAllowed(Candidate c, ControllerObservation o)
    {
        if (o.Economics?.EnterpriseSupply is { CityPlanning:true } && HasObligations(o) &&
            c.Steps.Any(step => step.Action.Kind is ActionKind.SellAvailableToCapital or ActionKind.SellProvincialOutput or
                ActionKind.SellCityGoods && o.OwnDeliveryContracts.Any(d => d.Supplier == Actor &&
                    d.UnprovidedQuantity > 0 && d.ItemId == step.Action.ItemId))) return false;
        string? reason = SimplePolicy && !SimpleGoal(c) && !HasObligations(o) && !(UsesEconomicPlanning && c.Goal=="SelectRecipe") ? "SimplePolicy" :
            FeasibilityFailure(c,o) ?? (HasObligations(o) && ExpansionGoal(c.Goal) ? "OutstandingObligation" :
                o.OwnSupplyRequests.Length>0 && c.Goal is ("SellCarried" or "SellOutput" or "HarvestForSale") ? "ReservedForOwnSupply" : null);
        if (reason is not null) ObserveCandidate(o.Tick,"Filtered",c,reason);
        return reason is null;
    }

    private bool Feasible(Candidate c, ControllerObservation o) => FeasibilityFailure(c,o) is null;

    private string? FeasibilityFailure(Candidate c, ControllerObservation o) =>
        c.Steps.Any(s => !TradeRules.Available(o.Retail != null,s.Action.Kind)) ? "Unavailable" :
        c.Steps.Length==0 ? "NoSteps" : c.Score<=0 ? "NonPositiveScore" :
        ExpansionGoal(c.Goal) && _state.Settings.ExpansionWeight<=0 ? "ExpansionDisabled" :
        c.Goal==_state.BlockedGoal && o.Tick<_state.BlockedUntilTick ? "RetryCooldown" :
        !EconomicFeasible(c,o) ? "EconomicFeasibility" : null;
    private ControllerDecision Choose(ControllerObservation o, Candidate[] candidates)
    {
        var ranked = candidates.OrderBy(c => c.Goal, StringComparer.Ordinal).ThenBy(c => c.Reason, StringComparer.Ordinal)
            .Select(c => (Candidate: c, Tie: RandomTie())).OrderByDescending(c => c.Candidate.Score).ThenBy(c => c.Tie).ToArray();
        if (ResearchObserver is not null)
            for (int i=0; i<Math.Min(16,ranked.Length); i++)
                ObserveCandidate(o.Tick,i==0?"Preferred":"Outranked",ranked[i].Candidate,ranked[i].Candidate.Reason);
        _state = _state with { Decisions = _state.Decisions + 1, NextDecisionTick = checked(o.Tick + _state.Settings.DecisionIntervalTicks) };
        if (ranked.Length == 0)
        {
            _state = _state with { Goal = "Idle", Reason = "NoFeasibleGoal", Plan = [], NextStep = 0 };
            return new(_state.Goal,_state.Reason,[]
#if DELSK_DEVELOPER
                ,Candidates:ImmutableArray<UtilityScore>.Empty
#endif
            );
        }
        var chosen=ranked[0].Candidate;
        RememberMarketIntent(chosen.Goal,chosen.Steps.Select(s=>s.Action));
        if(UsesEconomicPlanning&&chosen.Goal=="BuildProduction"&&StartupIndustry(o) is {} planned)
            _state=_state with{EconomyMemory=_state.EconomyMemory! with{ConstructionIndustry=planned.Id}};
        if(_state.Settings.Difficulty==NpcDifficulty.Hard)_state=_state with {StrategyTrace=candidates.Where(c=>c.Assessment is not null).Select(c=>c.Assessment!).ToArray()};
        _state = _state with { Goal=chosen.Goal,Reason=chosen.Reason,Plan=chosen.Steps,NextStep=0 };
        return new(chosen.Goal,Explain(chosen),[chosen.Steps[0].Action]
#if DELSK_DEVELOPER
            ,Candidates:ranked.Take(16).Select(r=>new UtilityScore(r.Candidate.Goal,r.Candidate.Reason,r.Candidate.Score,r.Candidate.Steps.Length)).ToImmutableArray()
#endif
        );
    }
    private ControllerDecision Wait(string reason) => new(_state.Goal, reason, [], Record: false);
    private IEnumerable<Candidate> Candidates(ControllerObservation o)
    {
        var settings = _state.Settings;
        var carrier = Carrier(o);
        long cash = o.Account.AvailableMinor;
        long freeVolume = FreeVolume(carrier);
        bool recovery = cash < (UsesStrategicMedium ? OperatingReserve(o) : settings.CashReserveMinor);
        // Liquidating carried goods also prevents a full personal inventory from deadlocking a new goal.
        foreach (var stock in carrier.Stock.Where(s => s.Quantity > s.Reserved))
        {
            long pile = Surplus(o, stock.ItemId, stock.Quantity - stock.Reserved);
            var offer = BestOffer(o, stock.ItemId, pile, o.Participant.Position);
            if (offer is null || pile <= 0) continue;
            long q = Math.Min(pile, offer.RemainingQuantity);
            var steps = new List<PlanStep>(); Move(steps, o.Participant.Position, offer.Position);
            steps.Add(new(new(ActionKind.SellAvailableToCapital, ItemId: stock.ItemId, Quantity: q, OfferId: offer.Id)));
            yield return new("SellCarried", stock.ItemId, 120000 + Rate(o, offer, q, o.Participant.Position) * settings.CashWeight, steps.ToArray());
        }
        foreach (var enterprise in o.Enterprises)
        {
            var recipe = o.Map.Recipes.Single(r => r.Id == enterprise.RecipeId);
            var input = Inventory(o, enterprise.InputId); var output = Inventory(o, enterprise.OutputId);
            var group = o.EmploymentGroups.Single(g => g.Id.Value == enterprise.Id.Value);
            long outputQ = Free(output, recipe.OutputItem);
            if (!PlansContinuousProduction && (outputQ >= Math.Max(1, settings.BatchQuantity / 4) || enterprise.ReasonCode == "NoOutputSpace"))
            {
                long q = Math.Min(outputQ, Math.Min(settings.BatchQuantity, freeVolume / Volume(o, recipe.OutputItem)));
                var offer = BestOffer(o, recipe.OutputItem, q, output.Position);
                if (q > 0 && offer is not null)
                {
                    q = Math.Min(q, offer.RemainingQuantity);
                    var steps = new List<PlanStep>(); Move(steps, o.Participant.Position, output.Position);
                    steps.Add(new(new(ActionKind.Transfer, ItemId: recipe.OutputItem, Quantity: q, Source: output.Id, Destination: carrier.Id)));
                    Move(steps, output.Position, offer.Position);
                    steps.Add(new(new(ActionKind.SellAvailableToCapital, ItemId: recipe.OutputItem, Quantity: q, OfferId: offer.Id)));
                    if (Reachable(o, output.Position) && Distance(o.Map, output.Position, offer.Position) >= 0)
                        yield return new("SellOutput", recipe.OutputItem, 90000 + Rate(o, offer, q, output.Position) * settings.CashWeight, steps.ToArray());
                }
            }
            // Stop expenses during cash recovery; the core retains WIP and gradually releases workers.
            if (recovery && enterprise.Enabled)
                yield return One("PreserveCash", "UnpaidPause", 200000, new(ActionKind.SetProductionEnabled, Enterprise: enterprise.Id, Enabled: false));
            if (!recovery && !enterprise.Enabled && enterprise.ReasonCode!="PreparingDemolition" && o.Development?.Preparing.Contains(enterprise.Id.Value)!=true && o.Development?.Projects.Any(p=>p.BuildingId==enterprise.Id.Value)!=true)
                yield return One("ResumeProduction", recipe.Id, 110000*settings.ProductionWeight/100, new(ActionKind.SetProductionEnabled, Enterprise: enterprise.Id, Enabled: true));
            long targetWage = settings.BaseWageMinor;
            if (group.Ready && group.Headcount < recipe.MinimumStaff && o.Tick >= _state.NextWageTick)
            {
                long competitor = o.LaborMarket.Where(g => g.OwnerId != Actor && g.Headcount > 0).Select(g => g.WageMinor).DefaultIfEmpty(targetWage).Max();
                targetWage = Math.Min(settings.MaximumWageMinor, Math.Max(targetWage, checked(competitor + settings.WageRaiseMinor)));
            }
            long announced = group.PendingWageMinor ?? group.WageMinor;
            if (_state.Settings.Difficulty<NpcDifficulty.Medium && !recovery && announced != targetWage && o.Tick >= _state.NextWageTick &&
                cash >= checked(targetWage * group.Capacity * settings.WageReviewTicks))
            {
                yield return WageCandidate(o, group, targetWage, 100000, recipe.Id);
            }
            foreach(var ingredient in recipe.Ingredients)
            if (!PlansContinuousProduction && !recovery && o.Development?.Preparing.Contains(enterprise.Id.Value)!=true &&
                Free(input, ingredient.ItemId) < Math.Max(ingredient.Quantity,InputTarget(o,input,recipe,ingredient)/2) && Need(o,ingredient.ItemId)>0)
            {
                long q = Math.Min(InputTarget(o,input,recipe,ingredient), Math.Min(freeVolume/Volume(o,ingredient.ItemId), InputSpace(o,input,recipe,ingredient.ItemId)));
                var sources = SupplySources(o,input);
                var steps = Acquire(sources, ingredient.ItemId, q);
                if (steps is not null && q >= (recipe.Ingredients.Length==1 && !RecipeStaffing(o)?ingredient.Quantity:1))
                {
                    var last = AcquisitionPosition(sources, ingredient.ItemId, q);
                    Move(steps, last, input.Position);
                    steps.Add(new(new(ActionKind.Transfer, ItemId: ingredient.ItemId, Quantity: q, Source: carrier.Id, Destination: input.Id)));
                    if (Distance(o.Map, last, input.Position) >= 0)
                        yield return new("SupplyProduction", ingredient.ItemId, 80000 * settings.ProductionWeight / 100, steps.ToArray());
                }
            }
        }
        // One primary production site per policy in this first baseline; expansion of chains belongs to P21.
        if (o.Development is null && !recovery && o.Enterprises.Length == 0 && carrier.Stock.All(s => s.Quantity == 0))
        foreach (var type in o.BuildingTypes.Where(t => t.Kind == BuildingKind.Production))
        {
            var level = type.Levels.Single(l => l.Level == 1);
            var recipe = o.Map.Recipes.Single(r => r.Id == level.RecipeId);
            if (!recipe.Uses(settings.PreferredInput)) continue;
            var offer = BestOffer(o, recipe.OutputItem, recipe.OutputQuantity, o.Participant.Position);
            long margin = offer is null ? 0 : checked(offer.UnitPriceMinor * recipe.OutputQuantity - RecipeInputValue(o,recipe) -
                recipe.EnergyPerBatchMinor - WorkshopRules.Payroll(o.Economics?.Workshops,settings.BaseWageMinor,recipe.RequiredStaff*recipe.FullStaffTicks));
            if (margin <= 0) continue;
            foreach (var plot in o.Plots.Where(p => p.BuildingId is null && !p.IsCorridor && !p.IsShopSite && p.ShopParticipantId is null &&
                (p.OwnerId is null || p.OwnerId == Actor) && (p.ReservedBy is null || p.ReservedBy == Actor)).OrderBy(p => p.Id.Value))
            {
                var footprint = type.Footprint.Select(offset => new Cell(plot.Position.X + offset.X, plot.Position.Z + offset.Z)).ToArray();
                var plots = footprint.Select(cell => o.Plots.FirstOrDefault(p => p.Position == cell && p.BuildingId is null &&
                    !p.IsCorridor && !p.IsShopSite && p.ShopParticipantId is null && (p.OwnerId is null || p.OwnerId == Actor) &&
                    (p.ReservedBy is null || p.ReservedBy == Actor))).ToArray();
                if (plots.Any(p => p is null)) continue;
                bool parcel = o.Economics?.IndustrialParcels is { Version: 1 };
                long cost = parcel ? checked(level.PriceMinor + ParcelPrice(o, plot)) : checked(level.PriceMinor + plots.Sum(p => p!.OwnerId is null ? p.PriceMinor : 0));
                long grant = o.ProvincialProgram is { Status: "Open", IndustryId: var funded } && funded == type.Id ? o.ProvincialProgram.ParcelRemaining + o.ProvincialProgram.ConstructionRemaining : 0;
                if (cash + grant < checked(cost + settings.CashReserveMinor) ||
                    level.Materials.Sum(m => checked(m.Quantity * Volume(o, m.ItemId))) > freeVolume) continue;
                var steps = new List<PlanStep>(); Cell current = o.Participant.Position; bool feasible = true;
                foreach (var material in level.Materials)
                {
                    var node = o.Map.ResourceNodes.Where(n=>AvailableResource(o,n)).FirstOrDefault(n => n.ItemId == material.ItemId && AvailableResource(o,n,material.Quantity) && Distance(o.Map, current, n.Position) >= 0);
                    if (node is null) { feasible = false; break; }
                    Move(steps, current, node.Position); steps.Add(new(new(ActionKind.Harvest, ItemId: material.ItemId, Quantity: material.Quantity)));
                    current = node.Position;
                }
                foreach (var part in parcel ? plot.OwnerId is null ? [plot] : [] : plots.Select(p => p!).Where(p => p.OwnerId is null))
                {
                    if (Distance(o.Map, current, part.Position) < 0) { feasible = false; break; }
                    Move(steps, current, part.Position); steps.Add(new(new(ActionKind.BuyPlot, Plot: part.Id))); current = part.Position;
                }
                if (!feasible || Distance(o.Map, current, plot.Position) < 0) continue;
                Move(steps, current, plot.Position);
                steps.Add(new(new(ActionKind.Build, Target: plot.Position, BuildingTypeId: type.Id)));
                long travel = Distance(o.Map, o.Participant.Position, plot.Position);
                yield return new("BuildProduction", type.Id + ":" + plot.Id.Value,
                    60000 * settings.ExpansionWeight / 100 + margin - Math.Max(0, travel), steps.ToArray());
            }
        }
        if (!MobileFleet(o) && !UsesEconomicPlanning && !recovery && o.Enterprises.Length > 0 && o.Equipment.Length == 0)
        {
            var type = o.EquipmentTypes.FirstOrDefault(t => t.ItemId == settings.PreferredInput);
            var level = type?.Levels.Single(l => l.Level == 1);
            var site = o.Resources.Where(r=>r.ItemId==settings.PreferredInput && MachineSite(o, r) && Reachable(o,r.Position))
                .OrderBy(r=>r.Owner==Actor?0:1).ThenBy(r=>Distance(o.Map,o.Participant.Position,r.Position)).FirstOrDefault();
            var node = site is null ? null : o.Map.ResourceNodes.Single(n=>n.Position==site.Position);
            long landCost=site is { Owner:null }?site.PurchasePriceMinor:0;
            if (type is not null && level is not null && node is not null && cash >= checked(level.PriceMinor + landCost + settings.CashReserveMinor))
            {
                var steps = new List<PlanStep>(); Move(steps, o.Participant.Position, node.Position);
                if(landCost>0)steps.Add(new(new(ActionKind.BuyResource,Target:node.Position)));
                steps.Add(new(new(ActionKind.BuyEquipment, Target: node.Position, EquipmentTypeId: type.Id)));
                yield return new("BuyExtraction", type.Id, 40000 * settings.ExpansionWeight / 100, steps.ToArray());
            }
        }
        foreach (var machine in o.Equipment)
        {
            if (recovery && machine.Mode == EquipmentMode.Automatic)
                yield return One("PreserveCash", "ExtractionPause", 200000, new(ActionKind.SetEquipmentMode, Equipment: machine.Id, Mode: EquipmentMode.Off));
            var type = o.EquipmentTypes.Single(t => t.Id == machine.TypeId);
            var level = type.Levels.Single(l => l.Level == machine.Level);
            if (!UsesStrategicMedium && machine.Deployed!=false && !recovery && machine.Mode != EquipmentMode.Automatic && machine.PersonalJobId == 0 &&
                cash >= checked(level.CrewCapacity * level.WageMinor * settings.WageReviewTicks) &&
                o.Population >= level.MinimumCrew + o.Enterprises.Sum(e => o.Map.Recipes.Single(r => r.Id == e.RecipeId).MinimumStaff))
                yield return One("AutomateExtraction", type.Id, 70000, new(ActionKind.SetEquipmentMode, Equipment: machine.Id, Mode: EquipmentMode.Automatic));
        }
        if (carrier.Stock.All(s => s.Quantity == 0))
        foreach (var node in o.Map.ResourceNodes.Where(n=>AvailableResource(o,n)))
        {
            long natural=o.Resources.Single(r=>r.Position==node.Position && r.ItemId==node.ItemId).Stock-o.Resources.Single(r=>r.Position==node.Position && r.ItemId==node.ItemId).Reserved;
            long q = Math.Min(natural, Math.Min(settings.BatchQuantity, freeVolume / Volume(o, node.ItemId)));
            var offer = BestOffer(o, node.ItemId, q, node.Position);
            if (q <= 0 || offer is null || !Reachable(o, node.Position)) continue;
            q = Math.Min(q, offer.RemainingQuantity);
            // Не тратим входной запас цеха на свободную продажу, когда можно
            // взять этот же лот прямо из накопителя. Договоры имеют свой план и срок.
            var stock = o.Equipment.Where(e => e.Deployed == true && e.Motion is null)
                .Select(e => Inventory(o,e.StorageId))
                .Where(i => Free(i,node.ItemId) >= q && Reachable(o,i.Position))
                .OrderBy(i => Distance(o.Map,o.Participant.Position,i.Position)).ThenBy(i => i.Id.Value)
                .FirstOrDefault();
            var steps = stock is null ? Acquire(o, node.ItemId, q) : new List<PlanStep>();
            if (steps is null) continue;
            if (stock is not null)
            {
                Move(steps,o.Participant.Position,stock.Position);
                steps.Add(StockTransfer(stock,carrier,node.ItemId,q));
            }
            var origin = stock?.Position ?? AcquisitionPosition(o, node.ItemId, q);
            if (Distance(o.Map, origin, offer.Position) < 0) continue;
            Move(steps, origin, offer.Position);
            steps.Add(new(new(ActionKind.SellAvailableToCapital, ItemId: node.ItemId, Quantity: q, OfferId: offer.Id)));
            long score = (recovery ? 150000 : 10000) + Rate(o, offer, q, origin) * settings.CashWeight;
            if (node.ItemId == settings.PreferredInput) score += 100;
            yield return new(recovery ? "RecoverCash" : "HarvestForSale", node.ItemId, score, steps.ToArray());
        }
    }
    private static Candidate One(string goal, string reason, long score, GameAction action)
        => new(goal, reason, score, [new(action)]);
    private static ControllerInventory Carrier(ControllerObservation o) => Inventory(o, o.Participant.InventoryId);
    private static ControllerInventory Inventory(ControllerObservation o, InventoryId id) => o.Inventories.Single(i => i.Id == id);
    private static long Free(ControllerInventory i, string item) => i.Stock.Where(s => s.ItemId == item).Sum(s => s.Quantity - s.Reserved);
    /// <summary>Свободный остаток сверх ещё не израсходованной поставки программы. Сама поставка не продаётся.</summary>
    internal static long Surplus(ControllerObservation o, string item, long pileFree)
    {
        long restricted = o.ProvincialProgram?.Restricted.Where(line => line.ItemId == item).Sum(line => line.Quantity) ?? 0;
        if (restricted <= 0) return pileFree;
        long total = o.Inventories.Sum(i => Free(i, item));
        return Math.Min(pileFree, Math.Max(0, total - restricted));
    }
    private static long FreeVolume(ControllerInventory i) => i.Capacity - i.OccupiedVolume - i.ReservedCapacity;
    private static long Volume(ControllerObservation o, string item) => o.Map.Items.Single(i => i.Id == item).UnitVolume;
    private static bool Reachable(ControllerObservation o, Cell target) => Distance(o.Map, o.Participant.Position, target) >= 0;
    private static void Move(List<PlanStep> steps, Cell source, Cell target)
    { if (source != target) steps.Add(new(new(ActionKind.MoveTo, Target: target))); }
    private static IEnumerable<ResourceNodeDefinition> SupplySites(ControllerObservation o, string item, long quantity)
    {
        var sites = o.Map.ResourceNodes.Where(n => n.ItemId == item && AvailableResource(o,n) &&
            AvailableResource(o,n,quantity) && Reachable(o,n.Position));
        return RecipeStaffing(o) ? sites.OrderBy(n => TravelTicks(o,o.Participant.Position,n.Position)) : sites;
    }
    private static Cell AcquisitionPosition(ControllerObservation o, string item, long q)
    {
        var own=o.ProductionContent is null?null:o.Inventories.Where(i=>i.Id!=o.Participant.InventoryId&&Free(i,item)>=q&&Reachable(o,i.Position)).OrderBy(i=>Distance(o.Map,o.Participant.Position,i.Position)).ThenBy(i=>i.Id.Value).FirstOrDefault();
        if(own is not null)return own.Position;
        var machine = o.Equipment.Where(m => o.EquipmentTypes.Single(t => t.Id == m.TypeId).Accepts(item) &&
            Free(Inventory(o, m.StorageId), item) >= q && Reachable(o, m.Position)).OrderBy(m => m.Id.Value).FirstOrDefault();
        return machine?.Position ?? SupplySites(o,item,q).First().Position;
    }
    private static List<PlanStep>? Acquire(ControllerObservation o, string item, long q)
    {
        if (q <= 0) return null;
        var own=o.ProductionContent is null?null:o.Inventories.Where(i=>i.Id!=o.Participant.InventoryId&&Free(i,item)>=q&&Reachable(o,i.Position)).OrderBy(i=>Distance(o.Map,o.Participant.Position,i.Position)).ThenBy(i=>i.Id.Value).FirstOrDefault();
        if(own is not null){var plan=new List<PlanStep>();Move(plan,o.Participant.Position,own.Position);plan.Add(new(new(ActionKind.Transfer,Source:own.Id,Destination:o.Participant.InventoryId,ItemId:item,Quantity:q)));return plan;}
        var machine = o.Equipment.Where(m => o.EquipmentTypes.Single(t => t.Id == m.TypeId).Accepts(item) &&
            Free(Inventory(o, m.StorageId), item) >= q && Reachable(o, m.Position)).OrderBy(m => m.Id.Value).FirstOrDefault();
        var node = SupplySites(o,item,q).FirstOrDefault();
        if (machine is null && node is null) return null;
        Cell source = machine?.Position ?? node!.Position;
        var steps = new List<PlanStep>(); Move(steps, o.Participant.Position, source);
        if (machine is not null)
            steps.Add(new(new(ActionKind.Transfer, ItemId: item, Quantity: q, Source: machine.StorageId, Destination: o.Participant.InventoryId)));
        else
        {
            var personal = o.Equipment.FirstOrDefault(m => m.Position == source && m.Mode == EquipmentMode.Personal &&
                o.EquipmentTypes.Single(t => t.Id == m.TypeId).Accepts(item));
            steps.Add(new(new(ActionKind.Harvest, ItemId: item, Quantity: q, Equipment: personal?.Id ?? default)));
        }
        return steps;
    }
    private static CapitalOfferView? BestOffer(ControllerObservation o, string item, long q, Cell source)
        => o.CapitalOffers.Where(a => a.ItemId == item && a.RemainingQuantity > 0 &&
            Distance(o.Map, source, a.Position) >= 0 && (a.ExpiresAtTick is null ||
            a.ExpiresAtTick>=o.Tick+TravelTicks(o,source,a.Position)+o.Map.TradeWindowTicks+2)).OrderByDescending(a => Rate(o, a, q, source)).ThenBy(a => a.Id).FirstOrDefault();
    private static long Rate(ControllerObservation o, CapitalOfferView offer, long q, Cell source)
    {
        long distance = Distance(o.Map, source, offer.Position);
        if (distance < 0 || q <= 0) return 0;
        long ticks = checked(TravelTicks(o,source,offer.Position) + q * o.Map.HarvestTicksPerUnit + o.Map.TradeWindowTicks + 1);
        return checked(Math.Min(q, offer.RemainingQuantity) * offer.UnitPriceMinor / ticks);
    }
    internal static int Distance(ControllerMap map, Cell from, Cell to)
    {
        if (from == to) return 0;
        if (to.X < 0 || to.Z < 0 || to.X >= map.Width || to.Z >= map.Height ||
            from.X < 0 || from.Z < 0 || from.X >= map.Width || from.Z >= map.Height) return -1;
        return Routes.GetValue(map, static m => new RouteField(m)).Distance(from,to);
    }

    // Одно поле расстояний на точку отправления. Храним только целые расстояния,
    // без хеш-таблицы на каждую из 5760 клеток и без массива соседей в цикле.
    private sealed class RouteField
    {
        private readonly int _stride;
        private readonly int[] _template;
        private readonly Dictionary<Cell,int[]> _from = new();

        public RouteField(ControllerMap map)
        {
            _stride = map.Width + 2;
            _template = new int[_stride*(map.Height+2)];
            for (int z=1; z<=map.Height; z++) Array.Fill(_template,-1,z*_stride+1,map.Width);
            foreach (var c in map.BlockedCells) _template[Index(c)]=0;
        }

        private int Index(Cell c) => (c.Z+1)*_stride+c.X+1;
        public int Distance(Cell from, Cell to)
        {
            if (_template[Index(to)] == 0) return -1;
            lock (_from)
            {
                if (!_from.TryGetValue(from,out var field))
                {
                    if (_from.Count >= 128) _from.Clear();
                    field=(int[])_template.Clone();
                    var queue=new Queue<int>();
                    int start=Index(from);
                    field[start]=0;
                    queue.Enqueue(start);
                    while (queue.TryDequeue(out int at))
                    {
                        Visit(at+1); Visit(at+_stride); Visit(at-1); Visit(at-_stride);
                        void Visit(int next)
                        {
                            if (field[next] != -1) return;
                            field[next]=field[at]+1;
                            queue.Enqueue(next);
                        }
                    }
                    _from.Add(from,field);
                }
                return field[Index(to)];
            }
        }
    }
    private static readonly ConditionalWeakTable<ControllerMap, RouteField> Routes = new();
}
