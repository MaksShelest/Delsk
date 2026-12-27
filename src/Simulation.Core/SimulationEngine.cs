using System.Text.Json;

namespace Simulation.Core;

/// <summary>Authoritative single-thread simulation. No renderer, files, model or wall clock.</summary>
public sealed partial class SimulationEngine
{
    public const string RulesVersion = "production-recipes-1";
    private readonly ScenarioDefinition _config;
    private readonly GridMap _map;
    private readonly Dictionary<string, ItemDefinition> _items;
    private readonly EconomyStore _economy;
    private readonly Dictionary<long, ActorState> _actors = [];
    private readonly Dictionary<long, EnterpriseState> _enterprises = [];
    private readonly Dictionary<long, CapitalOffer> _offers = [];
    private readonly Dictionary<string, ItemFlow> _flows;
    private readonly List<SimulationEvent> _events = [];
    private readonly List<SettlementView> _settlements = [];
    private readonly List<CommandEnvelope> _pending = [];
    private readonly Dictionary<string, CommandEnvelope> _seenCommands = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CommandResult> _results = new(StringComparer.Ordinal);
    private readonly HashSet<(long Actor, long Sequence)> _actorSequences = [];
    private readonly HashSet<long> _completedPersonalJobs = [];
    private readonly DeterministicRandom _allocationRandom;
    private readonly DeterministicRandom _commandRandom;
    private long _nextId = 1000;
    private long _eventSequence;
    private int _phase;
    private bool _stepping;
    // Во время голосования нет тика производства. Сверяем неизменяемые
    // чеки опыта полностью на первом бюллетене, а не для каждого избирателя.
    private bool _validatingBallot;
    private long _auditedBallotTick=-1;
    private bool SameBallotHistory => _validatingBallot && _auditedBallotTick==Tick;
    private readonly long _treasury;
    private readonly long _wages;
    private readonly long _capital;
    public long Tick { get; private set; }
    public bool TickLimitReached => Tick >= _config.MaxTicks;
    public string ConfigHash { get; }
    internal int CommandBudget => _config.MaxCommandsPerActorTick;

    public SimulationEngine(ScenarioDefinition config)
    {
        ScenarioValidation.Validate(config);
        // Caller cannot change the running rules by mutating a configuration array.
        _config = JsonSerializer.Deserialize<ScenarioDefinition>(
            JsonSerializer.Serialize(config, SimulationJson.Options), SimulationJson.Options)!;
        ConfigHash = ScenarioValidation.Hash(_config);
        _map = new(_config);
        _items = _config.Items.ToDictionary(i => i.Id, StringComparer.Ordinal);
        _flows = _items.Keys.ToDictionary(i => i, i => new ItemFlow(i), StringComparer.Ordinal);
        _economy = new(_items);
        _allocationRandom = new(unchecked(_config.Seed ^ 0xA110CA7EUL));
        _commandRandom = new(unchecked(_config.Seed ^ 0xC011A11DUL));
        _laborRandom = new(unchecked(_config.Seed ^ 0x1AB012UL));
        _marketRandom = new(unchecked(_config.Seed ^ 0xA0C710UL));
        _population = _config.Population;
        _treasury = CreateAccount("Treasury",_config.StartingTreasuryMinor); _economy.InitialMoney=_config.StartingTreasuryMinor; _wages = CreateAccount("WagesSink");
        _capital = CreateAccount("CapitalBudget");
        _economy.Treasury=_treasury;
        _economy.Industry=EconomyRules.Industry;
        if(EconomyRules.Industry is {} policy)
            _town=policy.City==null?new():new()
            {
                Facts=CityAccounts.Create(policy,_population),
                Wallet=new long[LivingCityRules.Groups], Spend=new long[LivingCityRules.Groups],
                Unmet=new long[LivingCityRules.Groups], Demand=new long[LivingCityRules.Groups], Living=LivingAccounts.Create(policy.City.Consumer),
                Consumers=policy.City.Consumer is { } market ? ConsumerHistory.Empty(market) : null
            };
        if (_town?.Consumers is { } history) PublishConsumption(history);
        foreach (var p in _config.Participants.OrderBy(p => p.Id))
        {
            long account = CreateAccount("Participant", p.CashMinor);
            _economy.InitialMoney = checked(_economy.InitialMoney + p.CashMinor);
            long inv = _nextId++;
            if (Policy?.Development?.StartingCart == true)
                _handcarts.Add(p.Id,new(new(p.Id),p.Position,true));
            _economy.Inventories.Add(inv, new(inv, p.Id, p.Position, PersonalCapacity(p.Id)));
            _actors.Add(p.Id, new(p.Id, account, inv, p.Position));
        }
        ApplyStartingRoster();
        var recipes = _config.Recipes.ToDictionary(r => r.Id, StringComparer.Ordinal);
        foreach (var e in _config.Enterprises.OrderBy(e => e.Id))
        {
            long input = _nextId++, output = _nextId++;
            _economy.Inventories.Add(input, new(input, e.OwnerId, e.Position, e.InputCapacity));
            _economy.Inventories.Add(output, new(output, e.OwnerId, e.Position, e.OutputCapacity));
            _enterprises.Add(e.Id, new(e, input, output, recipes[e.RecipeId]));
        }
        foreach (var node in _config.ResourceNodes) _resources.Add((node.Position,node.ItemId), new(node));
        InitializeLandAndBuildings();
        foreach (var o in _config.CapitalOffers.OrderBy(o => o.Id))
        {
            string hold = $"capital-offer:{o.Id}";
            long budget = checked(o.Quantity * o.UnitPriceMinor);
            var tx = _economy.Begin(0);
            tx.CreditExternal(_capital, budget, "CapitalOrderBudget");
            tx.HoldMoney(_capital, hold, budget); tx.Commit();
            _offers.Add(o.Id, new(o, hold));
        }
        _unemployed = checked(_population - EmploymentGroups().Sum(g => (long)g.Headcount));
        InitializeCapitalDemand();
        PayCommunity();
        RefreshCityDemand();
        InitializeElections();
        InitializeSupport();
        InitializeStorage();InitializeDevelopmentBuildings();InitializeProductionContent();InitializeFleet();InitializePreparedAssets();InitializeRoads();InitializeBilling(); ServiceAssets();
        Emit("WorldCreated");
        ValidateInvariants();
    }
    private long CreateAccount(string kind, long balance = 0)
    {
        long id = _nextId++;
        _economy.Accounts.Add(id, new(id, kind, balance)); return id;
    }
    private void Emit(string type, long? actor = null, long entity = 0, string item = "",
        long quantity = 0, long money = 0, string reason = "", string? command = null)
        => _events.Add(new(++_eventSequence, Tick, _phase, type,
            actor.HasValue ? new ParticipantId(actor.Value) : null, entity, item, quantity, money, reason, command));

    public SimulationEvent[] EventsSince(long afterSequence)
    {
        // Journal sequences are contiguous and one-based, including after checkpoint restore.
        int start = (int)Math.Clamp(afterSequence, 0, _events.Count);
        var events = new SimulationEvent[_events.Count - start];
        _events.CopyTo(start, events, 0, events.Length);
        return events;
    }
    public (int Events, int Commands, int Postings) HistoryCounts => (_events.Count, _seenCommands.Count, _economy.Ledger.Count);
    public LedgerRecord[] Ledger() => LedgerSince(0);
    public LedgerRecord[] LedgerSince(int count) => _economy.Ledger.Skip(count).Select(x => new LedgerRecord(x.Tick,
        new(x.DebitAccount), new(x.CreditAccount), x.AmountMinor, x.Reason)).ToArray();
    public CommandResult? Result(string commandId) => _results.GetValueOrDefault(commandId);
    public CommandResult? Enqueue(ParticipantId authenticatedActor, CommandEnvelope command)
    {
        if (command is null || command.Action is null || string.IsNullOrWhiteSpace(command.CommandId) ||
            command.CommandId.Length > 160 || command.Action.ItemId is null || command.Action.ItemId.Length > 50 ||
            command.Action.BuildingTypeId is null || command.Action.BuildingTypeId.Length > 50 ||
            command.Action.RecipeId is null || command.Action.RecipeId.Length > 50 ||
            command.Action.EquipmentTypeId is null || command.Action.EquipmentTypeId.Length > 50 ||
            (command.Action.Stops is { } stops && (stops.IsDefault || stops.Length > 32)) ||
            (command.Action.Terms is {} terms && (terms.ItemId is null || terms.ItemId.Length>50 ||
                !terms.Compensation.IsDefault && (terms.Compensation.Length>8 || terms.Compensation.Any(m=>m is null || m.ItemId is null || m.ItemId.Length>50)))) ||
            (command.Action.Compensation is { } compensation && (compensation.IsDefault || compensation.Length>8 || compensation.Any(m=>m is null || m.ItemId is null || m.ItemId.Length>50))))
            return new(command?.CommandId ?? "", ResultStatus.Rejected, "InvalidEnvelope", Tick);
        if (authenticatedActor != command.ActorId || !_actors.ContainsKey(authenticatedActor.Value))
            return new(command.CommandId, ResultStatus.Rejected, "NotAvailable", Tick);
        if (_seenCommands.TryGetValue(command.CommandId, out var previous))
            return previous == command ? _results.GetValueOrDefault(command.CommandId)
                : new(command.CommandId, ResultStatus.Rejected, "CommandIdConflict", Tick);
        if (command.LocalSequence <= 0 || command.IssuedAtTick < 0 || command.IssuedAtTick > Tick ||
            (command.NotBeforeTick <= command.IssuedAtTick && !IsImmediateBallot(command)&&!IsImmediateServiceDecision(command)) || command.ExpiresAtTick < command.NotBeforeTick ||
            command.NotBeforeTick > _config.MaxTicks || !Enum.IsDefined(command.Action.Kind))
            return new(command.CommandId, ResultStatus.Rejected, "InvalidEnvelope", Tick);
        if (WaitingForBallots && !IsImmediateBallot(command)) return new(command.CommandId, ResultStatus.Rejected, "ElectionInProgress", Tick);
        if (IsImmediateBallot(command) && (!WaitingForBallots || command.IssuedAtTick != Tick))
            return new(command.CommandId, ResultStatus.Rejected, "ElectionClosed", Tick);
        if(IsImmediateServiceDecision(command)&&(command.IssuedAtTick!=Tick||_stepping||!HasCommittedBoundary()))return new(command.CommandId,ResultStatus.Rejected,"InvalidEnvelope",Tick);
        if (!_actorSequences.Add((command.ActorId.Value, command.LocalSequence)))
            return new(command.CommandId, ResultStatus.Rejected, "SequenceReused", Tick);
        _seenCommands.Add(command.CommandId, command);
        if (_cacheHashes) _commandsHash.Added(command.CommandId);
        if(IsImmediateServiceDecision(command))return ApplyServiceDecision(command);
        if (WaitingForBallots)
        {
            _phase = 9;
            Execute(command);
            _validatingBallot=true;
            try
            {
                ValidateInvariants();
                _auditedBallotTick=Tick;
            }
            finally { _validatingBallot=false; }
            return _results[command.CommandId];
        }
        _pending.Add(command); return null;
    }
    /// <summary>Границы фаз для профиля хоста. Обработчик не меняет мир.</summary>
    public event Action<int>? StepPhaseBoundary;
    public void Step()
    {
        if (WaitingForBallots) return;
        if (_stepping) throw new InvalidOperationException("Step is not reentrant");
        if (TickLimitReached) throw new InvalidOperationException("Scenario tick limit reached");
        _stepping = true;
        try
        {
            StepPhaseBoundary?.Invoke(-1);
            if (_flowsObserved is not null) { BeginFlowTick(); ObserveLegs(); }
            _motionAttempts.Clear();
            ++Tick; _phase = 0; AdvanceFleet(); AdvanceStorageConstruction(); AdvanceWorkshopInstallations(); AdvanceProductionContent(); AdvanceOverflow(); AdvanceResourceIntervals(); MaintainRoadFreightTimes(); ApplyWages();
            var due = _pending.Where(c => c.NotBeforeTick <= Tick).ToArray();
            foreach (var c in due) _pending.Remove(c);
            var actors = due.Select(c => c.ActorId.Value).Distinct().Order().ToArray();
            _commandRandom.Shuffle(actors);
            var rank = actors.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);
            var ordered = due.OrderBy(c => rank[c.ActorId.Value]).ThenBy(c => c.LocalSequence).ToArray();
            var allowed = new List<CommandEnvelope>();
            foreach (var group in ordered.GroupBy(c => c.ActorId.Value))
                foreach (var c in group.Select((c, n) => (c, n)))
                    if (c.n >= _config.MaxCommandsPerActorTick) Reject(c.c, "CommandBudgetExceeded");
                    else if (c.c.ExpiresAtTick < Tick) Reject(c.c, "CommandExpired");
                    else allowed.Add(c.c);
            StepPhaseBoundary?.Invoke(0);
            _phase = 1;
            foreach (var c in allowed.Where(c => IsManagement(c.Action.Kind))) Execute(c);
            StepPhaseBoundary?.Invoke(1);
            _phase = 2; AdvanceServiceMovement(); AdvanceTrafficAssistance(); AdvanceEquipmentMovements(); AdvanceMovements(); AdvanceLogisticsMovements();
            StepPhaseBoundary?.Invoke(2);
            _phase = 3; AcceptLogisticsArrivals(); ReserveSupportResources();
            foreach (var c in allowed.Where(c => !IsManagement(c.Action.Kind))) Execute(c);
            AdvanceTransfers(); AdvanceServiceHandling(); AdvanceOverflow(); ReserveSupportResources();
            StepPhaseBoundary?.Invoke(3);
            _phase = 4; AdvanceHarvests(); AdvanceWork(); AdvanceRoadWorks(); ServiceAssets();
            StepPhaseBoundary?.Invoke(4);
            _phase = 5;
            if (Policy is {} policy)
            {
                // Частные смены уже отработаны. Переводим людей лишь со следующего тика.
                PayCommunity();
                AdvanceLabor();
                AssignCivicJobs(_town!, policy);
            }
            else { AdvanceLabor(); PayCommunity(); }
            AdvanceSupplyPlans();
            AdvanceDelegations();
            StepPhaseBoundary?.Invoke(5);
            _phase = 6; CloseVehiclePurchases(); CloseCapitalWindows(); AdvanceMarketWindows(); CloseBuyWindows(); AdvanceCapitalDemand(); ServeConsumerOrders(); RefreshCityDemand(); AdvanceRetail(); AdvanceInstitutions();
            StepPhaseBoundary?.Invoke(6);
            _phase = 7; AdvanceServices(); AdvanceOverflow(true); ExpirePlotReservations(); ExpirePurchases(); ExpireDelivery(); ExpireCapitalOrders(); ExpireSupport(); ExpireNegotiations();AdvanceIndustryQuests();AdvanceBilling();
            StepPhaseBoundary?.Invoke(7);
            _phase = 8; AdvanceElections();
            StepPhaseBoundary?.Invoke(8);
            _phase = 9; CreditIndustrialSales(); AdvanceCityStage(); RefreshTimedMoveEstimates(); ValidateInvariants(); Emit("TickCommitted");
            if (_flowsObserved is not null) EndFlowTick();
            StepPhaseBoundary?.Invoke(9);
        }
        finally { _stepping = false; }
    }
    private void Reject(CommandEnvelope c, string reason)
    {
        _results[c.CommandId] = new(c.CommandId, ResultStatus.Rejected, reason, Tick);
        if (_cacheHashes) _resultsHash.Added(c.CommandId);
        Emit("CommandRejected", c.ActorId.Value, reason: reason, command: c.CommandId);
    }
    private void Execute(CommandEnvelope c)
    {
        try
        {
            if (!TradeRules.Available(EconomyRules.FreeTrade, LiveMarket, c.Action.Kind)) throw new RuleViolation("NotAvailable");
            // Отзыв выводится только из авторства действующей редакции.
            if (!Enum.IsDefined(c.Action.TradeReason) || c.Action.TradeReason==TradeReason.Withdrew)
                throw new RuleViolation("InvalidTradeReason");
            if (c.Action.Quantity < 0) throw new RuleViolation("InvalidQuantity");
            ActorState actor = _actors[c.ActorId.Value];
            GuardDemolition(c.Action,actor.Id);
            if (_logistics.TryGetValue(c.Action.Logistics.Value,out var controlled) && controlled.Owner == actor.Id &&
                _runs.ContainsKey(controlled.VehicleId) && c.Action.Kind is ActionKind.SetTransportRoute or ActionKind.SetLogisticsEnabled
                    or ActionKind.SetLogisticsInbound or ActionKind.SetLogisticsStorage or ActionKind.SetLogisticsProduction or ActionKind.QueueLogisticsJob)
                throw new RuleViolation("RouteActive");
            var access = AccessFor(c.ActorId, c.Action);
            // Existing local handlers retain their established privacy/busy/resource error order.
            if (!access.Allowed && (c.Action.Kind>=ActionKind.PackGoods || actor.Job?.Kind == MunicipalJob ||
                c.Action.Kind is ActionKind.AcceptKit or ActionKind.CancelKit or ActionKind.DeliverKit or ActionKind.StartMunicipalShift or ActionKind.CancelMunicipalShift ||
                c.Action.Kind == ActionKind.SetWage || NewTradingAction(c.Action.Kind)))
                throw new RuleViolation(access.ReasonCode);
            switch (c.Action.Kind)
            {
                case ActionKind.OfferWholesale: case ActionKind.AcceptWholesale: case ActionKind.EndWholesale:
                case ActionKind.CollectWholesale: HandleWholesale(actor,c); break;
                case ActionKind.FinishItinerary: FinishItinerary(actor,c.Action.VehicleId); break;
                case ActionKind.PackGoods: PackGoods(actor,c.Action); break;
                case ActionKind.SetProductCard: SetProductCard(actor,c.Action); break;
                case ActionKind.PackDelivery: PackDelivery(actor,c.Action); break;
                case ActionKind.SetShelf: SetShelf(actor, c.Action); break;
                case ActionKind.BuyGoods: BuyGoods(actor, c.Action, c.CommandId); break;
                case ActionKind.PublishNeed: PublishNeed(actor, c.Action); break;
                case ActionKind.SetItinerary: ChangeItinerary(actor, c.Action); break;
                case ActionKind.StopDeliveryServiceHandling: case ActionKind.PickupDeliveryService: case ActionKind.UnloadDeliveryService: case ActionKind.NavigateDeliveryService: case ActionKind.SetServiceAutomation: case ActionKind.ForceCloseDeliveryService: ServiceExecutionCommand(actor,c); break;
                case ActionKind.SetDeliveryService: case ActionKind.RequestDeliveryService: case ActionKind.AcceptDeliveryService: case ActionKind.RejectDeliveryService: case ActionKind.ConfirmDeliveryService: case ActionKind.CancelDeliveryService: case ActionKind.ViewDeliveryService: ServiceCommand(actor,c); break;
                case ActionKind.PayInvoice: case ActionKind.ViewInvoice: case ActionKind.SetAutoPay: BillingCommand(actor,c); break;
                case ActionKind.BuyVehicle: BuyVehicle(actor,c); break;
                case ActionKind.StartRoadCell: StartRoadCell(actor,c); break;
                case ActionKind.SetRoadCellEnabled: SetRoadCellEnabled(actor,c); break;
                case ActionKind.SetRoadWork: SetRoadWork(actor,c); break;
                case ActionKind.AcceptRoadOrder: AcceptRoadOrder(actor,c); break;
                case ActionKind.TurnVehicle: TurnVehicle(actor,c); break;
                case ActionKind.BuyHandcart:
                case ActionKind.AttachHandcart:
                case ActionKind.ParkHandcart: ChangeHandcart(actor,c); break;
                case ActionKind.BoardVehicle: BoardVehicle(actor,c); break;
                case ActionKind.LeaveVehicle: LeaveVehicle(actor,c); break;
                case ActionKind.AssignVehicle: BindVehicle(actor,c); break;
                case ActionKind.InstallVehicleKit: InstallVehicleKit(actor,c); break;
                case ActionKind.BuildLoadingPlatform: BuildLoadingPlatform(actor,c); break;
                case ActionKind.SetTransportRoute: SetTransportRoute(actor,c); break;
                case ActionKind.StopTransfer: StopTransfer(actor, c); break;
                case ActionKind.MoveEquipment: MoveEquipment(actor, c); break;
                case ActionKind.SetExtractionRoute: SetExtractionRoute(actor, c); break;
                case ActionKind.BuyResource: AcquireResource(actor, c, false); break;
                case ActionKind.LeaseResource: AcquireResource(actor, c, true); break;
                case ActionKind.MoveTo: StartMove(actor, c); break;
                case ActionKind.Harvest: StartHarvest(actor, c); break;
                case ActionKind.StartHarvesting: StartHarvesting(actor, c); break;
                case ActionKind.AcceptKit:
                case ActionKind.CancelKit:
                case ActionKind.DeliverKit: HandleKit(actor,c); break;
                case ActionKind.StartMunicipalShift:
                case ActionKind.CancelMunicipalShift: MunicipalShift(actor,c); break;
                case ActionKind.StopHarvest: StopHarvest(actor, c); break;
                case ActionKind.Transfer: Transfer(actor, c); break;
                case ActionKind.PrepareDemolition: PrepareDemolition(actor,c);break;
                case ActionKind.CancelDemolitionPreparation: CancelDemolitionPreparation(actor,c);break;
                case ActionKind.DemolishBuilding: ExecuteDemolition(actor,c,false);break;
                case ActionKind.CancelConstruction: ExecuteDemolition(actor,c,true);break;
                case ActionKind.TakeOverflow: TakeOverflow(actor,c);break;
                case ActionKind.SetProductionEnabled: SetProduction(actor, c); break;
                case ActionKind.SellCityGoods: SellCityGoods(actor, c); break;
                case ActionKind.SellAvailableToCapital: StartSale(actor, c); break;
                case ActionKind.CancelCapitalSale: CancelSale(actor, c); break;
                case ActionKind.ReservePlot: ReservePlot(actor, c); break;
                case ActionKind.BuyPlot: BuyPlot(actor, c); break;
                case ActionKind.CancelPlotReservation: CancelPlotReservation(actor, c); break;
                case ActionKind.Build: Build(actor, c); break;
                case ActionKind.UpgradeBuilding: UpgradeBuilding(actor, c); break;
                case ActionKind.BuyImport: BuyImport(actor,c); break;
                case ActionKind.ModernizeWorkshop: ModernizeWorkshop(actor,c); break;
                case ActionKind.SetRecipe: SetRecipe(actor, c); break;
                case ActionKind.PrepareEnterpriseExpansion: PrepareDevelopment(actor,c); break;
                case ActionKind.CancelExpansionPreparation: PrepareDevelopment(actor,c,true); break;
                case ActionKind.BuyExpansionLand: BuyExpansionLand(actor,c); break;
                case ActionKind.AcceptIndustryQuest: AcceptIndustryQuest(actor,c); break;
                case ActionKind.AbandonIndustryQuest: AbandonIndustryQuest(actor,c); break;
                case ActionKind.OutfitWorkshop: OutfitWorkshop(actor, c); break;
                case ActionKind.AssignWorkshopWorkers: AssignWorkshopWorkers(actor, c); break;
                case ActionKind.SetWage: SetWage(actor, c); break;
                case ActionKind.PlaceEquipment: PlaceEquipment(actor,c); break;
                case ActionKind.PackEquipment: PackEquipment(actor,c); break;
                case ActionKind.BuyEquipment: BuyEquipment(actor, c); break;
                case ActionKind.UpgradeEquipment: UpgradeEquipment(actor, c); break;
                case ActionKind.SetEquipmentMode: SetEquipmentMode(actor, c); break;
                case ActionKind.ProposeTrade: ProposeTrade(actor,c); break;
                case ActionKind.CounterTrade: CounterTrade(actor,c); break;
                case ActionKind.AcceptTrade: AcceptTrade(actor,c); break;
                case ActionKind.RejectTrade: RejectTrade(actor,c); break;
                case ActionKind.ChangeSellOffer: ChangeSellOffer(actor, c); break;
                case ActionKind.CreateSellOffer: CreateSellOffer(actor, c); break;
                case ActionKind.SubmitBuyRequest: SubmitBuyRequest(actor, c); break;
                case ActionKind.RaiseBid: RaiseBid(actor, c); break;
                case ActionKind.WithdrawBid: WithdrawBid(actor, c); break;
                case ActionKind.CollectPurchase: CollectPurchase(actor, c); break;
                case ActionKind.SetSupplyPolicy: SetSupplyPolicy(actor, c); break;
                case ActionKind.CreateBuyOffer: CreateBuyOffer(actor, c); break;
                case ActionKind.AcceptDeliveryQuantity: AcceptDeliveryQuantity(actor, c); break;
                case ActionKind.WithdrawSupplyRequest: WithdrawSupplyRequest(actor, c); break;
                case ActionKind.CancelBuyOffer: CancelBuyOffer(actor, c); break;
                case ActionKind.DeliverContract: DeliverContract(actor, c); break;
                case ActionKind.BuyLogistics: BuyLogistics(actor, c); break;
                case ActionKind.UpgradeLogistics: UpgradeLogistics(actor, c); break;
                case ActionKind.SetLogisticsContract: SetLogisticsContract(actor, c); break;
                case ActionKind.SetLogisticsStorage: SetLogisticsStorage(actor, c); break;
                case ActionKind.SetLogisticsProduction: SetLogisticsOwnDestination(actor, c, production: true); break;
                case ActionKind.SetLogisticsInbound: SetLogisticsInbound(actor, c); break;
                case ActionKind.QueueLogisticsJob: QueueLogisticsJob(actor, c); break;
                case ActionKind.SetLogisticsEnabled: SetLogisticsEnabled(actor, c); break;
                case ActionKind.ProposeSupport: ProposeSupport(actor, c); break;
                case ActionKind.AcceptSupport: AcceptSupport(actor, c); break;
                case ActionKind.RejectSupport: RejectSupport(actor, c); break;
                case ActionKind.SignSupport: SignSupport(actor, c); break;
                case ActionKind.SetVoteChoice: SetVoteChoice(actor, c); break;
                case ActionKind.ContinueAfterVictory: ContinueAfterVictory(actor, c); break;
                case ActionKind.ChooseStartingSpecialization: ChooseStartingSpecialization(actor, c); break;
                case ActionKind.AcceptProvincialSupport: AcceptProvincialSupport(actor, c); break;
                case ActionKind.CollectProvincialSupply: CollectProvincialSupply(actor, c); break;
                case ActionKind.SellProvincialOutput: SellProvincialOutput(actor, c); break;
                default: throw new RuleViolation("UnknownAction");
            }
            _results[c.CommandId] = new(c.CommandId, ResultStatus.Accepted, "Accepted", Tick);
            if (_cacheHashes) _resultsHash.Added(c.CommandId);
            IndexTradeCommand(c,Tick);
            Emit("CommandAccepted", actor.Id, command: c.CommandId);
        }
        catch (RuleViolation ex) { Reject(c, ex.ReasonCode); }
        catch (OverflowException) { Reject(c, "ArithmeticOverflow"); }
    }
    // Каталог заказов дополняется целыми периодами. Данные заявок и остатки живые.
    private CapitalOffer[] _orderedOffers = [];
    private CapitalOfferView[] _expiredOffers = [];
    private int _expiredCount;
    private bool _orderedDeadlines;

    // Опубликованный заказ не открывается повторно после истечения срока.
    // Держим исходные объекты для полной сверки, снимка, хеша и журнала.
    private ArraySegment<CapitalOffer> CurrentOrders()
    {
        if (_orderedOffers.Length != _offers.Count)
        {
            _orderedOffers = _offers.Values.OrderBy(o => o.Definition.Id).ToArray();
            _orderedDeadlines = _config.CapitalDemand is not null;
            for (int i = 1; i < _orderedOffers.Length && _orderedDeadlines; i++)
                _orderedDeadlines = _orderedOffers[i - 1].ExpiresAtTick <= _orderedOffers[i].ExpiresAtTick;
            Array.Resize(ref _expiredOffers, _orderedOffers.Length);
        }
        // В день закрытия заявка ещё доступна до фазы расчёта.
        while (_orderedDeadlines && _expiredCount < _orderedOffers.Length &&
            _orderedOffers[_expiredCount].ExpiresAtTick < Tick)
        {
            var order = _orderedOffers[_expiredCount];
            if (order.Remaining != 0 || order.Cutoff.HasValue || order.Requests.Count + order.SupplyRequests.Count != 0)
                throw new InvalidOperationException("Expired order still has claims");
            _expiredOffers[_expiredCount++] = order.Snapshot();
        }
        return new(_orderedOffers, _expiredCount, _orderedOffers.Length - _expiredCount);
    }

    private CapitalOfferView[] OfferViews(out HashSet<long> sellers)
    {
        var current = CurrentOrders();
        var result = new CapitalOfferView[_orderedOffers.Length];
        Array.Copy(_expiredOffers, result, _expiredCount);
        sellers = [];
        int index = _expiredCount;
        foreach (var offer in current)
        {
            result[index++] = offer.Snapshot();
            if (offer.Requests.Count > 0) sellers.UnionWith(offer.Requests.Keys);
        }
        return result;
    }

    private bool HasSale(long actor) => CurrentOrders().Any(o => o.Requests.TryGetValue(actor,out var sale) && (!Automated||sale.InventoryId==_actors[actor].Inventory));
    private void RequireIdle(ActorState actor)
    { if (actor.Job is not null || HasSale(actor.Id) || HasTransfer(actor.Id)) throw new RuleViolation("ParticipantBusy"); }
    private void StartMove(ActorState actor, CommandEnvelope c)
    {
        if(Roads is not null&&DrivenVehicle(actor.Id) is {} roadVehicle)
        {StartRoadMove(actor,roadVehicle,c);return;}
        if (actor.Job is not null && !IsHarvest(actor.Job) || HasSale(actor.Id)) RequireIdle(actor);
        Cell[] path = PersonalMovementPath(actor,c.Action.Target);
        long arrival = checked(Tick + PersonalPathTicks(actor,path));
        if (path.Length > 1) foreach (var t in _transfers.Values.Where(t=>t.Owner.Value==actor.Id).ToArray()) CancelTransfer(t,"MovementStarted");
        if (path.Length > 1 && IsHarvest(actor.Job)) CancelHarvest(actor, "MovementStarted");
        actor.HeadingX = 0; actor.HeadingZ = 0; actor.OffsetX = TravelCenter; actor.OffsetZ = TravelCenter;
        if (path.Length == 1) { SyncDrivenVehicle(actor); return; }
        actor.FacingX = Math.Sign(path[1].X - path[0].X); actor.FacingZ = Math.Sign(path[1].Z - path[0].Z);
        actor.Job = new(_nextId++, "Move", Tick, arrival, path, "", 0, "", c.CommandId){TimedEdges=UsesAcceleratedMovement?new long[path.Length-1]:null};
        SyncDrivenVehicle(actor);
        Emit("MovementStarted", actor.Id, actor.Job.Id, reason: arrival.ToString(System.Globalization.CultureInfo.InvariantCulture), command: c.CommandId);
    }
    private void StartHarvest(ActorState actor, CommandEnvelope c)
    {
        RequireIdle(actor);
        if (DrivenVehicle(actor.Id) is not null) throw new RuleViolation("LeaveVehicleFirst");
        if (c.Action.Quantity <= 0) throw new RuleViolation("InvalidQuantity");
        if (c.Action.Equipment.Value != 0) { StartEquipmentHarvest(actor, c); return; }
        RequireActionLocation(actor, c.Action, "NoResourceNode");
        long end = checked(Tick + checked(c.Action.Quantity * _config.HarvestTicksPerUnit));
        RequireResource(actor.Id, actor.Position, c.Action.ItemId, c.Action.Quantity);
        string hold = $"harvest:{c.CommandId}";
        var tx = _economy.Begin(Tick);
        tx.ReserveCapacity(actor.Inventory, hold, c.Action.ItemId, c.Action.Quantity); tx.Commit();
        actor.Job = new(_nextId++, "Harvest", Tick, end, [], c.Action.ItemId, c.Action.Quantity, hold, c.CommandId);
        ClaimResource(actor.Job.Id, actor.Position, c.Action.Quantity);
        Emit("HarvestStarted", actor.Id, actor.Job.Id, c.Action.ItemId, c.Action.Quantity, command: c.CommandId);
    }
    private void Transfer(ActorState actor, CommandEnvelope c)
    {
        RequireIdle(actor);
        if (!_economy.Inventories.TryGetValue(c.Action.Source.Value, out var source) ||
            !_economy.Inventories.TryGetValue(c.Action.Destination.Value, out var destination) ||
            source.Owner != actor.Id || destination.Owner != actor.Id)
            throw new RuleViolation("NotAvailable");
        if (_logistics.Values.Any(l => l.VehicleId == 0 && (l.Cargo == source.Id || l.Cargo == destination.Id)))
            throw new RuleViolation("ManagedCargo");
        RequireActionLocation(actor, c.Action);
        if((IsGround(source.Id)||IsGround(destination.Id))&&!TransferCarrier(actor,source.Id)&&!TransferCarrier(actor,destination.Id))throw new RuleViolation("GroundManualOnly");
        if (_equipment.Values.Any(e => (e.Storage==source.Id || e.Storage==destination.Id) && e.Motion is not null)) throw new RuleViolation("EquipmentBusy");
        if (!CanTransferVehicle(actor,source.Id,c.Action.ItemId) || !CanTransferVehicle(actor,destination.Id,c.Action.ItemId)) throw new RuleViolation("VehicleBusy");
        RequireProductionItem(destination.Id,c.Action.ItemId);
        BeginTransfer(actor,c,source.Id,destination.Id,c.Action.ItemId,c.Action.Quantity);
    }
    private void SetProduction(ActorState actor, CommandEnvelope c)
    {
        var e = OwnProductionUnit(actor, c.Action);
        if(c.Action.Enabled&&Modernizing(e.Definition.Id))throw new RuleViolation("ConstructionInProgress");
        if(c.Action.Enabled&&PreparingDevelopment(ProductionParent(e.Definition.Id))&&e.Batch is null)throw new RuleViolation("PreparingDevelopment");
        if(c.Action.Enabled&&Development is not null&&StorageWorkAt(e.Definition.Position))throw new RuleViolation("ConstructionInProgress");
        e.Enabled = c.Action.Enabled;
        if (!e.Enabled) e.Reason = "UserPaused";
        Emit("ProductionSettingChanged", actor.Id, e.Definition.Id, reason: e.Enabled ? "Enabled" : "UserPaused", command: c.CommandId);
    }
    private void AdvanceMovements()
    {
        _pedestrianArrivals.Clear();
        foreach (var actor in _actors.Values.OrderBy(a => a.Id))
        {
            if (actor.Job is not { Kind: "Move" } job || job.StartTick >= Tick) continue;
            if(Roads is not null&&DrivenVehicle(actor.Id) is {} roadVehicle)
            {AdvanceRoadMove(actor,roadVehicle,job);continue;}
            int startIndex = job.PathIndex, startSegment = job.SegmentTicks;
            if (UsesAcceleratedMovement)
            {
                AdvanceFastPersonalMove(actor, job);
                if (actor.Job is null) RecordPedestrianArrival(actor, job, startIndex, startSegment);
                continue;
            }
            ++job.SegmentTicks;
            if (job.SegmentTicks < PersonalMoveTicks(actor,job.Path[job.PathIndex],job.Path[job.PathIndex+1])) continue;
            job.SegmentTicks = 0; ++job.PathIndex; actor.Position = job.Path[job.PathIndex];
            actor.OffsetX = TravelCenter; actor.OffsetZ = TravelCenter;
            _economy.Inventories[actor.Inventory].Position = actor.Position; SyncDrivenVehicle(actor);
            if (Tick >= job.CompletionTick && CompleteMovement(actor.Id, job.Id))
                RecordPedestrianArrival(actor, job, startIndex, startSegment);
        }
    }
    internal bool CompleteMovement(long actorId, long jobId)
    {
        if (!_actors.TryGetValue(actorId, out var actor) || actor.Job is not { Kind: "Move" } job ||
            job.Id != jobId || Tick < job.CompletionTick || !_completedPersonalJobs.Add(jobId)) return false;
        actor.Position = job.Path[^1]; actor.OffsetX = TravelCenter; actor.OffsetZ = TravelCenter;
        _economy.Inventories[actor.Inventory].Position = actor.Position; SyncDrivenVehicle(actor);
        actor.Job = null;
        Emit("MovementArrived", actor.Id, jobId, command: job.CommandId); return true;
    }
    private void AdvanceHarvests()
    {
        foreach (var actor in _actors.Values.OrderBy(a => a.Id))
        {
            if (actor.Job is { Kind: MunicipalJob } shift && Tick >= shift.CompletionTick)
            {
                CompleteShift(actor,shift);
                continue;
            }
            if (actor.Job is not { } job || !IsHarvest(job) || Tick < job.CompletionTick) continue;
            long total = checked(_flows[job.Item].Harvested + job.Quantity);
            var tx = _economy.Begin(Tick);
            tx.ReleaseCapacity(PersonalHarvestInventory(actor,job), job.CapacityHold); tx.AddStock(PersonalHarvestInventory(actor,job), job.Item, job.Quantity); tx.Commit();
            ConsumeResource(job.Id);
            if (job.EquipmentId != 0)
            {
                _equipment[job.EquipmentId].PersonalJobId = 0;
                Emit("PersonalEquipmentHarvestCompleted", actor.Id, job.EquipmentId, job.Item, job.Quantity, command: job.CommandId);
            }
            _flows[job.Item].Harvested = total;
            _completedPersonalJobs.Add(job.Id); actor.Job = null;
            Emit("HarvestCompleted", actor.Id, job.Id, job.Item, job.Quantity, command: job.CommandId);
            if(job.Kind=="EquipmentHarvestLoop")
            {
                var machine=_equipment[job.EquipmentId];machine.Completed=checked(machine.Completed+1);
                try{StartEquipmentHarvest(actor,_seenCommands[job.CommandId]);}
                catch(RuleViolation ex) when(ex.ReasonCode is "NoCapacity" or "NoOutputSpace" or "ResourceDepleted" or "NoResourceRights")
                {machine.Reason=ex.ReasonCode=="NoCapacity"?"NoOutputSpace":ex.ReasonCode;Emit("HarvestLoopStopped",actor.Id,job.Id,job.Item,reason:ex.ReasonCode,command:job.CommandId);}
            }
            if (job.Kind == "HarvestLoop")
            {
                try { BeginHarvestCycle(actor, job.Item, job.CommandId); }
                catch (RuleViolation ex) when (ex.ReasonCode is "NoCapacity" or "ResourceDepleted" or "NoResourceRights")
                { Emit("HarvestLoopStopped", actor.Id, job.Id, job.Item, reason: ex.ReasonCode, command: job.CommandId); }
            }
        }
    }
    public WorldView Inspect()
    {
        var offers = OfferViews(out var sellers);
        return new(Tick, _nextId, _allocationRandom.State, ConfigHash,
            _economy.Accounts.Values.OrderBy(a => a.Id).Select(a => new AccountView(new(a.Id), a.Kind, a.Balance, a.Reserved)).ToArray(),
            _economy.Inventories.Values.OrderBy(i => i.Id).Select(i => new InventoryView(new(i.Id), new(i.Owner), i.Position,
                i.Capacity, i.Occupied(_items), i.Incoming, i.Stock.OrderBy(x => x.Key, StringComparer.Ordinal)
                    .Select(x => new StockView(x.Key, x.Value, i.Reserved(x.Key)){Packed=i.Packed(x.Key), SavedFifths=2*i.Packed(x.Key)*_items[x.Key].UnitVolume,
                        FreeBoxes=i.Boxes==null?default:[..i.Boxes.Where(b=>b.Item==x.Key&&b.Hold=="").Select(b=>b.Units)]}).ToArray(),i.Overflow.Count==0?null:i.Overflow.Values.OrderBy(l=>l.Id).Select(l=>l with{Warned=l.Warned.ToArray()}).ToArray())).ToArray(),
            _actors.Values.OrderBy(a => a.Id).Select(a => new ParticipantView(new(a.Id), new(a.Account), new(a.Inventory), a.Position,
                a.Job is not null || sellers.Contains(a.Id) || HasTransfer(a.Id), a.Job is { Kind: "Move" } move ? move.Path[^1] : null, a.Job?.CompletionTick)).ToArray(),
            _enterprises.Values.Where(e=>!Demolished(e.Definition.Id)).OrderBy(e => e.Definition.Id).Select(e => new EnterpriseView(new(e.Definition.Id), new(e.Definition.OwnerId),
                new(e.Input), new(e.Output), e.Enabled, e.Group.Headcount, e.Reason, e.Batch?.Id ?? 0,
                e.Batch?.WorkDone ?? 0, e.Batch?.WorkRequired ?? 0, e.Completed, e.EnergyPaid,
                e.Recipe.Id, e.Definition.Level, e.Definition.Capacity, e.Definition.WorkRateMultiplier) {
                    Delegation = e.Delegation,
                    SupplyPlans = ContinuousSupply is null ? default : e.SupplyPlans,
                    BatchRecipeId=e.Batch?.RecipeId??"",BatchInputs=e.Batch is {} batch?batch.Inputs:[],Workshops=WorkshopViews(e.Definition.Id),Installations=InstallationViews(e.Definition.Id)}).ToArray(),
            _flows.Values.OrderBy(f => f.Id, StringComparer.Ordinal).Select(f => new FlowView(f.Id, f.Initial, f.Harvested,
                f.RecipeInput, f.Produced, f.Exported, f.ConstructionInput,f.Lost,f.ConstructionRecovered,ImportQuantity(f.Id),f.ProvincialSupplied,f.FinalUse)).ToArray(),
            offers,
            _settlements.ToArray(), _population, FreeResidents,
            _economy.InitialMoney, _economy.ExternalIn, _economy.ExternalOut, LandViews(), BuildingViews(),
            EmploymentGroups().OrderBy(g => g.Id).Select(g => g.View()).ToArray(),
            checked(_population - _config.Population), _lastGrowthPeriod, EquipmentViews(), MarketOfferViews(), MarketBidViews(), _marketAllocations.ToArray(), BuyOfferViews(), SupplyRequestViews(), _deliveryContracts.ToArray(), LogisticsViews(), CapitalDemandState(), ElectionState());
    }
    public ParticipantObservation Observe(ParticipantId actorId) => Observe(actorId, includeCatalogs:true);
    private ParticipantObservation Observe(ParticipantId actorId, bool includeCatalogs)
    {
        if (!_actors.ContainsKey(actorId.Value)) throw new ArgumentException("Participant not available");
        var view = _controllerBatchView??Inspect(); var actor = view.Participants.Single(a => a.Id == actorId);
        return new(Tick, actor, view.Accounts.Single(a => a.Id == actor.AccountId),
            view.Inventories.Where(i => i.OwnerId == actorId).ToArray(), view.Enterprises.Where(e => e.OwnerId == actorId).ToArray(), view.CapitalOffers,
            view.Plots, view.Buildings.Where(b => b.OwnerId == actorId).ToArray(), includeCatalogs ? CopyBuildingCatalog() : [],
            view.EmploymentGroups.Where(g => g.OwnerId == actorId).ToArray(),
            view.EmploymentGroups.Select(g => new PublicEmploymentView(g.Id, g.OwnerId, g.Role, g.Headcount, g.Capacity, g.PendingWageMinor ?? g.WageMinor)).ToArray(),
            view.Population, view.Unemployed, view.Equipment.Where(e => e.OwnerId == actorId).ToArray(), includeCatalogs ? CopyEquipmentCatalog() : [], view.MarketOffers.Where(o => o.Status != MarketOfferStatus.Closed || o.Seller == actorId || view.MarketAllocations.Any(a => a.OfferId == o.Id && a.Buyer == actorId && a.RemainingQuantity > 0)).ToArray(),
            view.MarketBids.Where(b => b.Buyer == actorId).ToArray(),
            view.MarketAllocations.Where(a => a.Buyer == actorId || a.Seller == actorId).ToArray(), Market, view.BuyOffers.Where(o => o.Status == "Open" || o.Buyer == actorId).ToArray(),
            view.SupplyRequests.Where(r => r.Supplier == actorId).ToArray(),
            view.DeliveryContracts.Where(d => d.Supplier == actorId || d.Buyer == actorId).ToArray(), Delivery, view.Logistics.Where(l => l.OwnerId == actorId).ToArray(), Logistics, _controllerBatchPrices??PublicCapitalPrices(false), _controllerBatchHistory??PublicCapitalPrices(true), ObserveElections(actorId), ObserveSupport(actorId), _controllerBatchEconomy??PublicEconomy()) { CityDemand = CityDemand, Resources = _controllerBatchResources??ResourceSites(),Negotiations=ObserveNegotiations(actorId),NegotiationRules=NegotiationRules,TradingParticipants=TradingParticipants() };
    }
    public string ComputeStateHash() => ComputeStateHash(Inspect());

    // Hosting passes the snapshot it just read for this tick's metrics.
    internal string ComputeStateHash(WorldView world, Action<string, int>? measured = null, bool cached = true)
    {
        var options = SimulationJson.Options;
        if (!_cacheHashes && cached) return StreamHash(PrepareHash(world, false));
        var payload = PrepareHash(world, cached);
        if (cached)
        {
            measured?.Invoke("prepare", 0);
            return (_hashWriter ??= new CanonicalHash()).Compute(payload, measured);
        }
        if (measured is null) return ScenarioValidation.Hash(payload, options);
        measured("prepare", 0);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload, options);
        measured("serialize", bytes.Length);
        string digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        measured("sha256", 0);
        return digest;
    }

    // Не больше одного читателя закрытых буферов. Добавление команд на следующем
    // тике затрагивает только список ключей. Блоки меняются исключительно после барьера.
    private Task<string>? _readingHash;
    internal Task<string> StartSampleHash(WorldView world, Action<string,int>? measured)
    {
        var payload = PrepareHash(world, true);
        measured?.Invoke("prepare", 0);
        var writer = _hashWriter ??= new CanonicalHash();
        writer.Prepare(payload, measured);
        return _readingHash = Task.Run(() => writer.Digest(measured));
    }

    private object PrepareHash(WorldView world, bool cached)
    {
        if (_readingHash is { } reader)
        {
            reader.GetAwaiter().GetResult();
            _readingHash = null;
        }
        object payload = StatePayload(world, cached);
        if(SupplyProfile!=null)payload=new {Payload=payload,Boxes=_economy.Inventories.Values.Where(i=>i.Boxes!=null)
            .OrderBy(i=>i.Id).Select(i=>new {i.Id,Groups=i.Boxes!.ToArray()}).ToArray()};
        if (SaveRetail() is { } retail) payload = new { Payload = payload, Retail = retail };
        if(HasGroundStorage)payload=new{Payload=payload,Storage=CaptureStorage()};
        if(CaptureDemolition() is {} demolition)payload=new{Payload=payload,Demolition=demolition,RetiredBuildings=BuildingViews(true).Where(b=>Demolished(b.Id.Value)).ToArray(),RetiredEnterprises=_enterprises.Values.Where(e=>Demolished(e.Definition.Id)).OrderBy(e=>e.Definition.Id).Select(e=>new{e.Definition,e.Input,e.Output,Recipe=e.Recipe.Id,e.Enabled,e.Completed,e.EnergyPaid,Group=e.Group.View()}).ToArray()};
        if (CaptureWorkshops() is {} workshops) payload = new { Payload = payload, Workshops = workshops };
        if(InspectProductionContent() is {} content)payload=new{Payload=payload,ProductionContent=content};
        if(InspectFleet() is {} fleet)payload=new{Payload=payload,Fleet=fleet};
        if(InspectRoads() is {} roads)payload=new{Payload=payload,Roads=roads};
        if(InspectBilling() is {} billing)payload=new{Payload=payload,Billing=billing};
        if(InspectServices() is {} services)payload=new{Payload=payload,Services=services};
        if(InspectDevelopment() is {} development)payload=new{Payload=payload,Development=development};
        if(CaptureStartingSpecializations() is { } chosen)payload=new{Payload=payload,StartingSpecializations=chosen};
        if(CaptureProvincialSupport() is { } program)payload=new{Payload=payload,ProvincialSupport=program};
        if(SaveIndustry() is {} industry)payload=new{Payload=payload,Industry=industry};
        if(_basket is not null)payload=new{Payload=payload,CityBasket=_basket};
        if(CaptureHandcarts() is { } carts)payload=new{Payload=payload,Handcarts=carts};
        // Срок удержания зависит от последнего оплаченного тика группы. Индекс
        // восстанавливается из журнала, дублировать дату в каждом срезе найма не нужно.
        if (_config.Labor?.Industrial is not null)
            payload = new { Payload = payload, LastCrewPayments = world.EmploymentGroups
                .Where(g => g.Role is EmploymentRole.Production or EmploymentRole.Extraction)
                .Select(g => LastCrewPayment(g.Id.Value)).ToArray() };
        var travel = TravelDeviation();
        if (travel is not null) payload = new { Payload = payload, Travel = travel };
        return payload;
    }

    internal object StatePayload(WorldView world) => StatePayload(world, false);
    private object StatePayload(WorldView world, bool cached) => new
    {
        Transfers = _transfers.Values.OrderBy(t=>t.Id).ToArray(), EquipmentMotionIntervals = _equipment.Values.OrderBy(e=>e.Id).Select(e=>new { e.Id,e.MovedAtTick }).ToArray(), Resources = ResourceSites(), ResourceClaims = _resourceClaims.Values.OrderBy(c => c.JobId).ToArray(), World = world, Research = ResearchModifications, CityStage = _cityStage, Support = InspectSupport(), Negotiations=NegotiationState(), CommandRandom = _commandRandom.State, LaborRandom = _laborRandom.State, MarketRandom = _marketRandom.State,
        MoneyHolds = _economy.Accounts.OrderBy(x => x.Key).Select(x => new { x.Key, Holds = x.Value.Holds.OrderBy(h => h.Key, StringComparer.Ordinal).ToArray() }).ToArray(),
        InventoryHolds = _economy.Inventories.OrderBy(x => x.Key).Select(x => new { x.Key,
            Stock = x.Value.Reservations.OrderBy(h => h.Key, StringComparer.Ordinal).ToArray(),
            Capacity = x.Value.CapacityHolds.OrderBy(h => h.Key, StringComparer.Ordinal).ToArray() }).ToArray(),
        Jobs = _actors.OrderBy(x => x.Key).Select(x => new { x.Key, x.Value.Job }).ToArray(),
        Batches = _enterprises.OrderBy(x => x.Key).Select(x => new { x.Key, x.Value.Batch }).ToArray(),
        ExtractionBatches = _equipment.OrderBy(x => x.Key).Select(x => new { x.Key, x.Value.Batch }).ToArray(),
        Requests = RequestSnapshot(cached),
        CompletedJobs = _completedPersonalJobs.Order().ToArray(),
        Commands = cached ? _commandsHash.Snapshot(_seenCommands) : _seenCommands.OrderBy(x => x.Key, StringComparer.Ordinal).ToArray(),
        Results = cached ? _resultsHash.Snapshot(_results) : _results.OrderBy(x => x.Key, StringComparer.Ordinal).ToArray(),
        Pending = _pending.OrderBy(c => c.ActorId.Value).ThenBy(c => c.LocalSequence).ToArray(),
        Ledger = cached ? _ledgerHash.Journal(_economy.Ledger) : _economy.Ledger.Select(Posting).ToArray(), EventSequence = _eventSequence
    };
}
