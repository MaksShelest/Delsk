namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    private long EnergyAt(RecipeDefinition recipe, long work, long required) =>
        ParallelWorkshops && EconomyRules.Workshops!.CyclePercent is null
            ? checked((long)((Int128)EconomyRules.Workshops.ServiceMinorPerFullTick * work / 100))
            : checked((long)((Int128)recipe.EnergyPerBatchMinor * work / required));

    private void AdvanceProduction(EnterpriseState e)
    {
        if((PreparingDemolition(ProductionParent(e.Definition.Id))||PreparingDevelopment(ProductionParent(e.Definition.Id)))&&e.Batch is null){e.Enabled=false;e.Reason=PreparingDemolition(ProductionParent(e.Definition.Id))?"PreparingDemolition":"PreparingDevelopment";return;}
        if(Modernizing(e.Definition.Id)){e.Reason="ConstructionInProgress";return;}
        if (!e.Enabled) { e.Reason = "UserPaused"; return; }
        bool industrial = EconomyRules.Workshops?.StaffLimit.HasValue == true;
        if (industrial && e.Group.Wage == 0) { e.Reason = "NoPaidOffer"; return; }
        if (e.Group.Headcount < ProductionMinimum(e))
        {
            // При пустом складе найм ещё закрыт. Покажем именно причину закрытия.
            e.Reason = industrial && VacancyReason(e) is { } reason and not "Ready" ? reason : "NoStaff";
            return;
        }
        try
        {
            bool starting = e.Batch is null;
            int fullStaff = e.Definition.BuildingTypeId == "" ? e.Recipe.RequiredStaff : e.Definition.Capacity;
            long required = ParallelWorkshops ? checked(EconomyRules.Workshops!.BatchTicks(e.Recipe, e.Definition.Level, e.Completed) * 100) : checked(e.Recipe.FullStaffTicks * fullStaff);
            long id = e.Batch?.Id ?? _nextId;
            string hold = e.Batch?.Hold ?? $"batch:{id}";
            long previousWork = e.Batch?.WorkDone ?? 0;
            long work = ParallelWorkshops ? EconomyRules.Workshops!.Productivity(e.Group.Headcount, e.Recipe) : checked((long)Math.Min(e.Group.Headcount, fullStaff) * e.Definition.WorkRateMultiplier);
            var asset=_town==null?null:_service.GetValueOrDefault((false,ProductionParent(e.Definition.Id)));
            if(asset!=null)work=Math.Max(1,work*EfficiencyOf(asset)/100);
            long nextWork = Math.Min(required, checked(previousWork + work));
            long service = e.Batch?.Terms?.ServiceMinorPerFullTick ?? _config.Economy?.Workshops?.ServiceMinorPerFullTick ?? 0;
            long nextEnergy = EnergyAt(e.Recipe, nextWork, required);
            long energy = checked(nextEnergy - (e.Batch?.EnergyPaid ?? 0));
            long wageRate = ParallelWorkshops ? e.Batch?.Terms?.WageMinor ?? e.Group.Wage : e.Group.Wage;
            int paidStaff = EmployedOnRecipe(e, e.Group.Headcount);
            var (wage, remainder) = ParallelWorkshops
                ? EconomyRules.Workshops!.Accrue(wageRate, paidStaff, e.PayrollRemainder)
                : (checked(paidStaff * wageRate), 0);
            long newTotalEnergy = checked(e.EnergyPaid + energy);
            var scrap=starting && asset!=null && SupplyProfile!=null ? Defects(asset,e.Recipe) : null;
            var consumed = starting ? e.Recipe.Ingredients.ToDictionary(i=>i.ItemId,i=>checked(_flows[i.ItemId].RecipeInput+i.Quantity),StringComparer.Ordinal) : null;
            bool complete = nextWork == required;
            if(complete && asset!=null)
            {
                var plant=_buildings[asset.Id];
                int per=EconomyRules.Industry!.PerBox(e.Recipe.OutputItem,plant.Level);
                if(per>0&&(_economy.Inventories[asset.Bay].Free("box")+_economy.Inventories[e.Input].Free("box"))<
                    (asset.Packed[Array.IndexOf(PackItems,e.Recipe.OutputItem)]+e.Recipe.OutputQuantity)/per)
                {e.Reason="NoBoxes";return;}
            }
            long newProduced = complete ? checked(_flows[e.Recipe.OutputItem].Produced + e.Recipe.OutputQuantity)
                : _flows[e.Recipe.OutputItem].Produced;
            long newCompleted = complete ? checked(e.Completed + 1) : e.Completed;
            var experience=complete?PrepareProductionExperience(e,id):null;
            var tx = _economy.Begin(Tick);
            if (starting)
            {
                foreach(var ingredient in e.Recipe.Ingredients)tx.RemoveFreeStock(e.Input,ingredient.ItemId,ingredient.Quantity);
                if (scrap!=null)
                    foreach(var part in scrap.Where(x=>x.Quantity>0))
                        tx.RemoveFreeStock(e.Input,part.Item,part.Quantity);
                tx.ReserveCapacity(e.Output, hold, e.Recipe.OutputItem, e.Recipe.OutputQuantity);
            }
            var actor = _actors[e.Definition.OwnerId];
            if (wage > 0) tx.Pay(actor.Account, _wages, wage, "Wages");
            if (energy > 0) tx.Pay(actor.Account, _treasury, energy, "Energy");
            if (complete)
            {
                tx.ReleaseCapacity(e.Output, hold);
                tx.AddStock(e.Output, e.Recipe.OutputItem, e.Recipe.OutputQuantity);
            }
            tx.Commit();
            if(asset!=null)
            {
                asset.Points+=SupplyProfile==null?checked((int)(nextWork-previousWork)):100;
                if(complete)Pack(asset,_buildings[asset.Id],e.Recipe.OutputItem,e.Recipe.OutputQuantity);
            }
            if (_flowsObserved is not null)
                RecordWork(e, starting, complete, nextWork - previousWork, paidStaff, wage, energy);
            e.PayrollRemainder = remainder;
            RecordCrew(e.Group,paidStaff);
            if (starting)
            {
                ++_nextId; e.Batch = new(id, hold, required,e.Recipe.Id,e.Recipe.Ingredients);
                if (ParallelWorkshops)
                {
                    e.Batch.Terms = new(e.Recipe, wageRate, service);
                    _workshopTurns[e.Definition.Id] = _workshopStartSerial = checked(_workshopStartSerial + 1);
                    Emit("WorkshopBatchStarted", actor.Id, id, e.Recipe.Id, service, wageRate, e.Definition.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                foreach(var ingredient in e.Recipe.Ingredients)
                {
                    _flows[ingredient.ItemId].RecipeInput = consumed![ingredient.ItemId];
                    ConsumeProvincialInput(actor.Id, ingredient.ItemId, ingredient.Quantity);
                    Emit("ProductionBatchStarted",actor.Id,id,ingredient.ItemId,ingredient.Quantity);
                    if (scrap!=null)
                    {
                        var loss=scrap.Single(x=>x.Item==ingredient.ItemId);
                        asset!.Scrap??=new(StringComparer.Ordinal);
                        if(loss.Carry==0)asset.Scrap.Remove(loss.Item);
                        else asset.Scrap[loss.Item]=loss.Carry;
                        if(loss.Quantity>0)
                        {
                            _flows[loss.Item].RecipeInput+=loss.Quantity;
                            ConsumeProvincialInput(actor.Id,loss.Item,loss.Quantity);
                            Emit("DefectMaterial",actor.Id,id,loss.Item,loss.Quantity);
                        }
                    }
                }
            }
            e.Batch!.WorkDone = nextWork; e.Batch.EnergyPaid = nextEnergy;
            e.EnergyPaid = newTotalEnergy; e.Reason = "Working";
            if (wage > 0) Emit("WagesPaid", actor.Id, e.Definition.Id, quantity: EconomyRules.Workshops?.CyclePercent is null ? 0 : paidStaff, money: wage);
            if (energy > 0) Emit("EnergyPaid", actor.Id, e.Definition.Id, money: energy);
            if (complete)
            {
                _flows[e.Recipe.OutputItem].Produced = newProduced; e.Completed = newCompleted;
                if(experience is not null)GrantExperience(experience);
                e.Batch = null;
                Emit("ProductionCompleted", actor.Id, id, e.Recipe.OutputItem, e.Recipe.OutputQuantity);
            }
        }
        catch (RuleViolation ex)
        {
            e.Reason = ex.ReasonCode switch { "NoStock" => "NoInputs", "NoCapacity" => "NoOutputSpace", _ => ex.ReasonCode };
        }
        // A rules/config overflow in autonomous work is a failed simulation, not silent waiting.
    }
    private void StartSale(ActorState actor, CommandEnvelope c)
    {
        RequireIdle(actor);
        if (_offers.TryGetValue(c.Action.OfferId, out var pending) && (pending.SupplyRequests.ContainsKey(actor.Id)||Automated&&pending.Requests.ContainsKey(actor.Id)))
            throw new RuleViolation("ExistingDeliveryRequest");
        if (!_offers.TryGetValue(c.Action.OfferId, out var offer) || offer.Remaining <= 0 || offer.CreatedTick >= Tick || offer.ExpiresAtTick < Tick)
            throw new RuleViolation("NotAvailable");
        RequireActionLocation(actor, c.Action);
        if (c.Action.Quantity <= 0) throw new RuleViolation("InvalidQuantity");
        if (c.Action.ItemId != offer.Definition.ItemId) throw new RuleViolation("WrongItem");
        RequireProvincialSale(actor.Id, c.Action.ItemId, c.Action.Quantity);
        // A per-actor request may exceed the remaining order: allocation happens only at closing.
        long cutoff = offer.Cutoff ?? Math.Min(offer.ExpiresAtTick ?? long.MaxValue, checked(Tick + _config.TradeWindowTicks));
        string hold = $"capital-sale:{c.CommandId}";
        var tx = _economy.Begin(Tick);
        tx.ReserveStock(actor.Inventory, hold, c.Action.ItemId, c.Action.Quantity); tx.Commit();
        offer.Requests.Add(actor.Id, new(actor.Id, actor.Inventory, c.Action.Quantity, hold, c.CommandId));
        offer.Cutoff = cutoff;
        Emit("CapitalSaleRequested", actor.Id, offer.Definition.Id, c.Action.ItemId, c.Action.Quantity, command: c.CommandId);
    }
    private void CancelSale(ActorState actor, CommandEnvelope c)
    {
        if (!_offers.TryGetValue(c.Action.OfferId, out var offer) || !offer.Requests.TryGetValue(actor.Id, out var request))
            throw new RuleViolation("NotAvailable");
        var tx = _economy.Begin(Tick); tx.ReleaseStock(request.InventoryId, request.Reservation); tx.Commit();
        offer.Requests.Remove(actor.Id);
        Emit("CapitalSaleCancelled", actor.Id, offer.Definition.Id, command: c.CommandId);
        // The original cutoff remains, even if the last request is withdrawn.
    }
    private void CloseCapitalWindows()
    {
        foreach (var offer in CurrentOrders().Where(o => o.Cutoff <= Tick))
        {
            var requests = offer.Requests.Values.OrderBy(r => r.ActorId).ToArray();
            var future = offer.SupplyRequests.Values.OrderBy(r => r.Supplier.Value).ToArray();
            var allocated = AllocateFixedVolume(requests.Select(r => (r.ActorId, r.Quantity))
                .Concat(future.Select(r => (r.Supplier.Value, r.Quantity))).OrderBy(r => r.Item1).ToArray(), offer.Remaining);
            long volume = allocated.Values.Sum();
            // Stage the complete closing batch. Nothing is paid to an early processed request.
            var tx = _economy.Begin(Tick);
            long nextId = _nextId;
            var settlements = new List<SettlementView>();
            long exported = checked(_flows[offer.Definition.ItemId].Exported + requests.Sum(r => allocated[r.ActorId]));
            long remaining = checked(offer.Remaining - volume);
            foreach (var request in requests)
            {
                long q = allocated[request.ActorId];
                long payment = checked(q * offer.Definition.UnitPriceMinor);
                long contractId = nextId++;
                if (q > 0)
                {
                    long escrowAccount = nextId++;
                    tx.CreateAccount(escrowAccount, "ContractEscrow");
                    tx.Pay(_capital, escrowAccount, payment, "CapitalEscrow", offer.BudgetHold);
                    tx.ConsumeReserved(request.InventoryId, request.Reservation, q);
                    tx.Pay(escrowAccount, _actors[request.ActorId].Account, payment, "CapitalSettlement");
                }
                if (q < request.Quantity) tx.ReleaseStock(request.InventoryId, request.Reservation);
                settlements.Add(new(contractId, offer.Definition.Id, new(request.ActorId), offer.Definition.ItemId,
                    request.Quantity, q, payment, Tick, q > 0 ? "Fulfilled" : "NotAllocated"));
            }
            var contracts = new List<DeliveryContractView>(); long compensation = _capitalCompensation;
            foreach (var r in future)
            {
                long quantity = allocated[r.Supplier.Value];
                if (quantity > 0)
                {
                    if (compensation == 0) { compensation = nextId++; tx.CreateAccount(compensation, "CapitalCompensation"); }
                    contracts.Add(StageDelivery(tx, ref nextId, r, quantity, offer.Definition.ItemId,
                        offer.Definition.UnitPriceMinor, null, null, offer.Definition.Position, _capital, offer.BudgetHold));
                }
                else if (r.BondMinor > 0) tx.ReleaseMoney(_actors[r.Supplier.Value].Account, r.BondHold);
            }
            tx.Commit(); _capitalCompensation = compensation; _deliveryContracts.AddRange(contracts);
            foreach (var d in contracts) EmitDeliveryCreated(d);
            if(Automated)
                foreach(var sale in requests.Where(r=>r.InventoryId!=_actors[r.ActorId].Inventory))
                    if(_runs.Values.SingleOrDefault(r=>r.Owner==sale.ActorId&&VehicleLogistics(r.Vehicle)?.Cargo==sale.InventoryId) is {} run)
                    {
                        long units=allocated[sale.ActorId];
                        _runs[run.Vehicle]=run with {DeliveredVolume=run.DeliveredVolume+units*_items[offer.Definition.ItemId].UnitVolume};
                        Emit("RouteSold",sale.ActorId,run.Id,offer.Definition.ItemId,units,command:sale.CommandId);
                    }
            _nextId = nextId; _flows[offer.Definition.ItemId].Exported = exported;
            offer.Remaining = remaining; offer.Requests.Clear(); offer.SupplyRequests.Clear(); offer.Cutoff = null; ++offer.Window;
            _settlements.AddRange(settlements);
            foreach (var settlement in settlements)
                Emit("CapitalSaleSettled", settlement.Seller.Value, settlement.Id, settlement.ItemId,
                    settlement.Accepted, settlement.PaidMinor, settlement.Status);
            Emit("CapitalWindowClosed", entity: offer.Definition.Id, quantity: volume);
        }
    }
    public event Action<string>? InvariantBoundary;
    // Предел задаёт хост на границе шага. Не входит в сохранение и хеш.
    public int ValidationWorkers { get; set; } = 1;
    public long ParallelChecks { get; private set; }

    public void ValidateInvariants()
    {
        InvariantBoundary?.Invoke("$begin");
        IndexEvents(); // До параллельного чтения истории.
        // Только на закрытом для записи барьере Step. Обе проверки читают
        // первичные данные, используют локальные суммы и собственную копию RNG.
        // С подписчиком на границы сохраняем синхронное профилирование.
        if (ValidationWorkers >= 2 && _stepping && _phase == 9 &&
            InvariantBoundary is null && (_demandPeriods.Count >= 180 || _events.Count >= 50000))
        {
            ParallelChecks++;
            if (ValidationWorkers >= 4)
            {
                // Каждый проверяет свою проекцию после индексации. До выхода из барьера
                // дожидаемся всех, ошибку возвращаем в исходном порядке проверок.
                var demand = Task.Run(ValidateCapitalDemandInvariants);
                var support = Task.Run(ValidateSupportInvariants);
                var election = Task.Run(ValidateElectionInvariants);
                try { ValidateBeforeHistory(); }
                finally
                {
                    try { Task.WaitAll(demand, support, election); }
                    catch (AggregateException) { } // Ниже получаем исходное исключение без обёртки.
                }
                demand.GetAwaiter().GetResult();
                support.GetAwaiter().GetResult();
                election.GetAwaiter().GetResult();
                return;
            }
            var history = Task.Run(ValidateHistory);
            try { ValidateBeforeHistory(); }
            catch
            {
                // У более ранней проверки приоритет даже при двух ошибках.
                try { history.GetAwaiter().GetResult(); } catch (Exception) { }
                throw;
            }
            history.GetAwaiter().GetResult();
        }
        else
        {
            ValidateBeforeHistory();
            ValidateHistory();
        }
        ValidateElectionInvariants();InvariantBoundary?.Invoke("ValidateElectionInvariants");
    }

    private void ValidateHistory()
    {
        ValidateCapitalDemandInvariants();InvariantBoundary?.Invoke("ValidateCapitalDemandInvariants");
        ValidateSupportInvariants();InvariantBoundary?.Invoke("ValidateSupportInvariants");
    }

    private readonly Dictionary<string,CapitalOffer> _budgetOwners = new(StringComparer.Ordinal);

    private readonly Dictionary<string,long> _physicalTotals = new(StringComparer.Ordinal);
    private void ValidateBeforeHistory()
    {
        ValidateProductionContent();InvariantBoundary?.Invoke("ValidateProductionContent");ValidateStorage();InvariantBoundary?.Invoke("ValidateStorage");ValidateDemolition();InvariantBoundary?.Invoke("ValidateDemolition");ValidateWorkshops();InvariantBoundary?.Invoke("ValidateWorkshops");ValidateIndustryDevelopment();InvariantBoundary?.Invoke("ValidateIndustryDevelopment");ValidateDevelopmentBuildings();InvariantBoundary?.Invoke("ValidateDevelopmentBuildings");
        ValidateFleet();InvariantBoundary?.Invoke("ValidateFleet");ValidateRoads();InvariantBoundary?.Invoke("ValidateRoads");ValidateBilling();InvariantBoundary?.Invoke("ValidateBilling");ValidateServices();InvariantBoundary?.Invoke("ValidateServices");ValidateServiceExecution();InvariantBoundary?.Invoke("ValidateServiceExecution"); ValidateResearchAudit();InvariantBoundary?.Invoke("ValidateResearchAudit"); ValidateResources();InvariantBoundary?.Invoke("ValidateResources"); ValidateExtractionRoutes();InvariantBoundary?.Invoke("ValidateExtractionRoutes"); ValidateTransfers();InvariantBoundary?.Invoke("ValidateTransfers");
        if (_plots.Values.Where(p => p.Definition.IsShopSite).SelectMany(p => new[] { p.Owner, p.ReservedBy }.Where(a => a.HasValue))
            .GroupBy(a => a).Any(g => g.Count() > 1)) throw new InvalidOperationException("Shared shop site limit exceeded");
        _economy.Validate();InvariantBoundary?.Invoke("accounts-and-inventories");
        ValidateRetail();
        ValidateCityDemand();
        ValidateLaborInvariants();InvariantBoundary?.Invoke("ValidateLaborInvariants");
        foreach (var actor in _actors.Values)
        {
            if (!_map.Walkable(actor.Position) || _economy.Inventories[actor.Inventory].Position != actor.Position)
                throw new InvalidOperationException("Invalid carrier position");
            if (actor.OffsetX is < 0 or >= TravelUnitsPerCell || actor.OffsetZ is < 0 or >= TravelUnitsPerCell ||
                actor.HeadingX is < -1 or > 1 || actor.HeadingZ is < -1 or > 1 ||
                actor.FacingX is < -1 or > 1 || actor.FacingZ is < -1 or > 1 ||
                (actor.FacingX == 0 && actor.FacingZ == 0))
                throw new InvalidOperationException("Invalid travel position");
            if (actor.Job is { } job && _completedPersonalJobs.Contains(job.Id))
                throw new InvalidOperationException("I08: completed job still active");
        }
        InvariantBoundary?.Invoke("actors");
        _physicalTotals.Clear();
        foreach (var inventory in _economy.Inventories.Values)
        {
            foreach (var (item,quantity) in inventory.Stock)
                _physicalTotals[item]=checked(_physicalTotals.GetValueOrDefault(item)+quantity);
            foreach (var lot in inventory.Overflow.Values)
                _physicalTotals[lot.ItemId]=checked(_physicalTotals.GetValueOrDefault(lot.ItemId)+lot.Quantity);
        }
        foreach (var flow in _flows.Values)
        {
            if (flow.ProvincialSupplied != _provincialTotals.GetValueOrDefault(flow.Id)) throw new InvalidOperationException($"I05: {flow.Id} provincial supply");
            long physical = _physicalTotals.GetValueOrDefault(flow.Id);
            long expected = checked(flow.Initial + ImportQuantity(flow.Id) + flow.ProvincialSupplied + flow.Harvested + flow.Produced + ResearchStockDelta(flow.Id) - flow.RecipeInput - flow.FinalUse - flow.Exported - flow.ConstructionInput-flow.Lost+flow.ConstructionRecovered);
            if (physical != expected || expected < 0) throw new InvalidOperationException($"I05: {flow.Id} not conserved");
        }
        foreach (var e in ProductionUnits())
        {
            if (e.Batch is { } batch && (batch.WorkDone < 0 || batch.WorkDone >= batch.WorkRequired ||
                !_economy.Inventories[e.Output].CapacityHolds.ContainsKey(batch.Hold) || batch.RecipeId!=e.Recipe.Id ||
                batch.Inputs.IsDefault || !batch.Inputs.SequenceEqual(e.Recipe.Ingredients)))
                throw new InvalidOperationException("Invalid work in progress");
        }
        InvariantBoundary?.Invoke("flows-and-wip");
        var holds = _economy.Accounts[_capital].Holds;
        // Большинство заказов закрыто. Проверяем обратную связь по немногочисленным
        // удержаниям, а для ненулевого остатка по-прежнему требуем точную сумму.
        if (!_stepping || _budgetOwners.Count != _offers.Count)
        {
            _budgetOwners.Clear();
            foreach (var order in _offers.Values) _budgetOwners.Add(order.BudgetHold, order);
        }
        foreach (var hold in holds)
            if (_budgetOwners.TryGetValue(hold.Key, out var owner) && owner.Remaining == 0)
                throw new InvalidOperationException("Order budget differs from remaining quantity");
        foreach (var offer in _offers.Values)
        {
            long budget = checked(offer.Remaining * offer.Definition.UnitPriceMinor);
            if (offer.Remaining != 0 && holds.GetValueOrDefault(offer.BudgetHold) != budget)
                throw new InvalidOperationException("Order budget differs from remaining quantity");
            if (offer.Requests.Count == 0) continue;
            foreach (var request in offer.Requests.Values)
                if ((Automated && request.InventoryId != _actors[request.ActorId].Inventory
                        ? !_vehicles.Values.Any(v=>v.Owner.Value==request.ActorId&&VehicleCargo(v).Id==request.InventoryId&&
                            VehicleCargo(v).Position==offer.Definition.Position)
                        : _actors[request.ActorId].Position != offer.Definition.Position) ||
                    !_economy.Inventories[request.InventoryId].Reservations.TryGetValue(request.Reservation, out var reserved) ||
                    reserved.Quantity != request.Quantity || reserved.Item != offer.Definition.ItemId)
                    throw new InvalidOperationException("Reserved sale changed before closing");
        }
        InvariantBoundary?.Invoke("capital-budgets");
        ValidateLandInvariants();InvariantBoundary?.Invoke("ValidateLandInvariants");
        ValidateEquipmentInvariants();InvariantBoundary?.Invoke("ValidateEquipmentInvariants");
        ValidateNegotiations();InvariantBoundary?.Invoke("ValidateNegotiations");
        ValidateMarketInvariants();InvariantBoundary?.Invoke("ValidateMarketInvariants");
        ValidateDeliveryInvariants();InvariantBoundary?.Invoke("ValidateDeliveryInvariants");
        ValidateLogisticsInvariants();InvariantBoundary?.Invoke("ValidateLogisticsInvariants");
    }
}
