using Simulation.Core;

namespace Agents.Algorithmic;

public sealed partial class AlgorithmicController
{
    private sealed record SupplyTrip(long Quantity, long Ticks, PlanStep[] Steps);

    private IEnumerable<Candidate> ContinuousProductionCandidates(ControllerObservation o)
    {
        if (!PlansContinuousProduction) yield break;
        var carrier = Carrier(o);
        foreach (var enterprise in o.Enterprises)
        foreach (var line in ProductionWorkplaces(enterprise))
        {
            var unit = line.Unit;
            if (unit.ReasonCode is "PreparingDemolition" or "PreparingExpansion" ||
                o.Development?.Preparing.Contains(enterprise.Id.Value) == true ||
                o.Development?.Projects.Any(p => p.BuildingId == enterprise.Id.Value) == true) continue;

            var recipe = o.Map.Recipes.Single(r => r.Id == unit.RecipeId);
            var input = Inventory(o, unit.InputId);
            var output = Inventory(o, unit.OutputId);
            var group = o.EmploymentGroups.Single(g => g.Id == line.Group);
            int staff = Math.Max(recipe.MinimumStaff, group.Headcount > 0 ? group.Headcount :
                HiringEconomics.ExpectedStaff(o, group, Math.Max(group.WageMinor, _state.Settings.BaseWageMinor)));
            long rate = o.Economics?.Workshops is null ? 100 : Math.Max(1, o.Economics!.Workshops!.Productivity(staff, recipe));
            long cycle = Math.Max(1, (recipe.FullStaffTicks * 100L + rate - 1) / rate);
            long workLeft = unit.BatchId == 0 ? 0 : (Math.Max(0, unit.WorkRequired - unit.WorkDone) + rate - 1) / rate;
            var sale = AheadOfFullOutput(o, unit, recipe, output, carrier, group, staff, cycle, workLeft);
            if (sale is not null) yield return sale;

            if (o.Account.AvailableMinor < (UsesLiquidityProduction ? WorkingCashFloor(o) : _state.Settings.CashReserveMinor) ||
                !ProductionWorthRunning(o, unit, line.Group))
                continue;
            foreach (var material in recipe.Ingredients)
            {
                string item = material.ItemId;
                long free = Free(input, item);
                long remaining = workLeft + free / material.Quantity * cycle;
                long room = InputSpace(o, input, recipe, item);
                if (room == 0 || o.OwnLogistics.Any(l => l.EnterpriseId == enterprise.Id && l.InboundEnabled &&
                    l.Trip is { } trip && trip.ItemId == item && trip.InboundSource.Value != 0 && trip.Quantity >= material.Quantity))
                    continue;

                // Вместимость ограничивает горизонт. Другим компонентам рецепта оставляется место.
                long cap = Math.Min(room, checked(material.Quantity * Math.Max(2L, 2 * _state.Settings.BatchQuantity / material.Quantity)));
                var tripPlan = ChooseSupplyTrip(o, carrier, input, material, cap, free, workLeft, cycle);
                if (tripPlan is not null)
                {
                    long overdue = Math.Max(0, tripPlan.Ticks + _state.Settings.DecisionIntervalTicks - remaining);
                    long score = (190000 + Math.Min(30, overdue) * 6500) * _state.Settings.ProductionWeight / 100;
                    if (UsesLiquidityProduction)
                        score -= Math.Min(score / 2, tripPlan.Ticks * _state.Settings.BaseWageMinor * 100 / tripPlan.Quantity);
                    yield return new("SupplyProduction", $"Forecast:{line.Workshop}:{item}", score, tripPlan.Steps);
                }
            }
        }
    }

    private SupplyTrip? ChooseSupplyTrip(ControllerObservation o, ControllerInventory carrier, ControllerInventory input,
        MaterialCost material, long cap, long stock, long workLeft, long cycle)
    {
        string item = material.ItemId;
        long volume = Volume(o, item);
        long held = Math.Min(Free(carrier, item), cap);
        long minimum = RecipeStaffing(o) ? 1 : material.Quantity;
        var trips = new List<SupplyTrip>();
        long etaToInput = RouteTicks(o, o.Participant.Position, input.Position);
        if (held > 0 && etaToInput < Unreachable && held + stock >= minimum)
        {
            long quantity = PlannedQuantity(held, etaToInput, material.Quantity, stock, cycle);
            // Не начинать отдельный рейс с остатком меньше партии, пока на линии есть сырьё.
            if (quantity >= material.Quantity || stock < material.Quantity)
            {
                var steps = new List<PlanStep>();
                Move(steps, o.Participant.Position, input.Position);
                steps.Add(StockTransfer(carrier, input, item, quantity));
                trips.Add(new(quantity, etaToInput + HandlingTicks(o, quantity * volume), steps.ToArray()));
            }
        }

        long personal = Math.Min(cap, FreeVolume(carrier) / volume);
        var stores = o.Inventories.Where(i => i.Id != carrier.Id && i.Id != input.Id &&
            !o.Enterprises.Any(e => e.InputId == i.Id) &&
            (o.Fleet is null || o.Fleet.Vehicles.All(v => v.Vehicle.CargoInventory != i.Id)) &&
            Free(i, item) >= minimum);
        foreach (var source in stores)
        {
            long firstLeg = RouteTicks(o, o.Participant.Position, source.Position);
            long secondLeg = RouteTicks(o, source.Position, input.Position);
            if (firstLeg < Unreachable && secondLeg < Unreachable)
            {
                long max = Math.Min(personal, Free(source, item));
                long travel = firstLeg + secondLeg;
                long quantity = PlannedQuantity(max, travel + 2 * HandlingTicks(o, max * volume), material.Quantity, stock, cycle);
                if (quantity >= minimum)
                {
                    var steps = new List<PlanStep>();
                    Move(steps, o.Participant.Position, source.Position);
                    steps.Add(StockTransfer(source, carrier, item, quantity));
                    Move(steps, source.Position, input.Position);
                    steps.Add(StockTransfer(carrier, input, item, quantity));
                    trips.Add(new(quantity, travel + 2 * HandlingTicks(o, quantity * volume), steps.ToArray()));
                }
            }
            AddVehicleTrips(o, source, input, material, cap, stock, cycle, trips);
        }
        foreach (var node in o.Map.ResourceNodes.Where(n => n.ItemId == item && AvailableResource(o, n, minimum)))
        {
            long first = RouteTicks(o, o.Participant.Position, node.Position);
            long second = RouteTicks(o, node.Position, input.Position);
            if (first >= Unreachable || second >= Unreachable) continue;
            var site = o.Resources.FirstOrDefault(r => r.Position == node.Position && r.ItemId == item);
            long max = Math.Min(personal, site is null ? personal : Math.Max(0, site.Stock - site.Reserved));
            long eta = first + second;
            long quantity = PlannedQuantity(max, eta + max * o.Map.HarvestTicksPerUnit, material.Quantity, stock, cycle);
            if (quantity < (RecipeStaffing(o) ? 1 : material.Quantity)) continue;
            var steps = new List<PlanStep>();
            Move(steps, o.Participant.Position, node.Position);
            steps.Add(new(new(ActionKind.Harvest, ItemId: item, Quantity: quantity, Target: node.Position)));
            Move(steps, node.Position, input.Position);
            steps.Add(StockTransfer(carrier, input, item, quantity));
            trips.Add(new(quantity, eta + quantity * o.Map.HarvestTicksPerUnit + HandlingTicks(o, quantity * volume), steps.ToArray()));
        }

        long coverage = workLeft + stock / material.Quantity * cycle;
        long review = _state.Settings.DecisionIntervalTicks;
        var best = trips.OrderBy(t => Math.Max(0, t.Ticks - coverage)).ThenBy(t => t.Ticks * 100 / t.Quantity)
            .ThenBy(t => t.Ticks).FirstOrDefault();
        if (best is null || coverage <= best.Ticks + review + cycle && stock < material.Quantity * 2)
            return best;
        return coverage <= best.Ticks + review ? best : null;
    }

    private void AddVehicleTrips(ControllerObservation o, ControllerInventory source, ControllerInventory destination,
        MaterialCost material, long cap, long stock, long cycle, List<SupplyTrip> trips)
    {
        if (o.Fleet is not { } fleet || fleet.Vehicles.Any(v => v.Vehicle.Driver == Actor.Value)) return;
        long volume = Volume(o, material.ItemId);
        foreach (var vehicle in fleet.Vehicles.Where(v => v.Vehicle.Driver == 0 && v.Logistics.Value == 0 &&
            v.State is not ("ServiceReserved" or "Installing") && v.Vehicle.Installation is null &&
            !v.Model.MaterialsOnly && v.Model.EquipmentTypeId is null))
        {
            var cargo = Inventory(o, vehicle.Vehicle.CargoInventory);
            if (cargo.OccupiedVolume != 0 || cargo.ReservedCapacity > 0) continue;
            long foot = RouteTicks(o, o.Participant.Position, vehicle.Position);
            if (foot >= Unreachable ||
                MovementTiming.TryFreightTicks(o, vehicle.Position, source.Position, vehicle.Model, vehicle.Vehicle.Id) is not long approach ||
                MovementTiming.TryFreightTicks(o, source.Position, destination.Position, vehicle.Model, vehicle.Vehicle.Id) is not long loaded) continue;
            long max = Math.Min(cap, Math.Min(Free(source, material.ItemId), FreeVolume(cargo) / volume));
            long travel = foot + approach + loaded + 2;
            long Handling(long units) => fleet.BaseHandling > 0
                ? (units * volume + fleet.LoadingRate(vehicle.Model,vehicle.Vehicle.HandlingLevel) - 1)
                  / fleet.LoadingRate(vehicle.Model,vehicle.Vehicle.HandlingLevel) + 1
                : HandlingTicks(o,units*volume);
            long quantity = PlannedQuantity(max, travel + 2 * Handling(max), material.Quantity, stock, cycle);
            if (quantity < (RecipeStaffing(o) ? 1 : material.Quantity)) continue;
            var steps = new List<PlanStep>();
            Move(steps, o.Participant.Position, vehicle.Position);
            steps.Add(new(new(ActionKind.BoardVehicle, VehicleId: vehicle.Vehicle.Id)));
            Move(steps, vehicle.Position, source.Position);
            steps.Add(StockTransfer(source, cargo, material.ItemId, quantity));
            Move(steps, source.Position, destination.Position);
            steps.Add(StockTransfer(cargo, destination, material.ItemId, quantity));
            steps.Add(new(new(ActionKind.LeaveVehicle, VehicleId: vehicle.Vehicle.Id)));
            trips.Add(new(quantity, travel + 2 * Handling(quantity), steps.ToArray()));
        }
    }

    private Candidate? AheadOfFullOutput(ControllerObservation o, EnterpriseView unit, RecipeDefinition recipe,
        ControllerInventory output, ControllerInventory carrier, EmploymentView group, int staff, long cycle, long workLeft)
    {
        string item = recipe.OutputItem;
        long volume = Volume(o, item);
        long quantity = Math.Min(Surplus(o, item, Free(output, item)), FreeVolume(carrier) / volume);
        if (quantity <= 0) return null;
        long first = RouteTicks(o, o.Participant.Position, output.Position);
        if (first >= Unreachable) return null;
        bool cashPressure = o.Account.AvailableMinor < (UsesLiquidityProduction
            ? checked(WorkingCashFloor(o) + ProductionBatchCost(o, recipe, group, staff, cycle))
            : _state.Settings.CashReserveMinor);
        long room = FreeVolume(output) / checked(volume * recipe.OutputQuantity);
        long fullIn = workLeft + room * cycle;
        long load = RecipeStaffing(o) ? Math.Min(recipe.OutputQuantity, carrier.Capacity / volume) : recipe.OutputQuantity;
        if (!cashPressure && quantity < load && fullIn > first + cycle) return null;
        long cost = ProductionBatchCost(o, recipe, group, staff, cycle);
        foreach (var offer in o.CapitalOffers.Where(a => a.ItemId == item && a.RemainingQuantity > 0)
            .OrderByDescending(a => Rate(o, a, quantity, output.Position)).ThenBy(a => a.Id))
        {
            long take = Math.Min(quantity, offer.RemainingQuantity);
            long second = RouteTicks(o, output.Position, offer.Position);
            long eta = first + HandlingTicks(o, take * volume) + second + o.Map.TradeWindowTicks + 3;
            if (second >= Unreachable || offer.ExpiresAtTick is long expiry && expiry < o.Tick + eta ||
                !UsesLiquidityProduction && checked(recipe.OutputQuantity * offer.UnitPriceMinor) <= cost) continue;
            bool urgent = unit.ReasonCode == "NoOutputSpace" || fullIn <= eta + _state.Settings.DecisionIntervalTicks;
            if (!urgent && !cashPressure && take < Math.Min(_state.Settings.BatchQuantity, RecipeStaffing(o) ? load : recipe.OutputQuantity * 2)) continue;
            // Запас готовой продукции может быть сырьём другого своего цеха.
            var steps = new List<PlanStep>();
            Move(steps, o.Participant.Position, output.Position);
            steps.Add(StockTransfer(output, carrier, item, take));
            Move(steps, output.Position, offer.Position);
            steps.Add(new(new(ActionKind.SellAvailableToCapital, OfferId: offer.Id, ItemId: item, Quantity: take)));
            long score = urgent || cashPressure ? 410000 : 115000;
            return new("SellOutput", $"Forecast:{unit.Id.Value}:{item}", score + Rate(o, offer, take, output.Position), steps.ToArray());
        }
        return null;
    }

    private const long Unreachable = long.MaxValue / 1000;

    private long WorkingCashFloor(ControllerObservation o) => checked(_state.Settings.CashReserveMinor + ExecutionReserve(o) +
        o.EmploymentGroups.Sum(group => group.Headcount * Math.Max(group.WageMinor, group.PendingWageMinor ?? 0)) *
        _state.Settings.DecisionIntervalTicks);

    private bool FundedBatch(ControllerObservation o, EnterpriseView e, RecipeDefinition recipe, EmploymentView group)
    {
        long wage = Math.Max(Math.Max(group.WageMinor, group.PendingWageMinor ?? 0), _state.Settings.BaseWageMinor);
        int staff = Math.Max(recipe.MinimumStaff, group.Headcount > 0 ? group.Headcount : HiringEconomics.ExpectedStaff(o, group, wage));
        long rate = o.Economics?.Workshops is null ? 100 : Math.Max(1, o.Economics!.Workshops!.Productivity(staff, recipe));
        long cycle = Math.Max(1, (recipe.FullStaffTicks * 100L + rate - 1) / rate);
        long cost = ProductionBatchCost(o, recipe, group with { WageMinor = wage }, staff, cycle);
        if (o.Population == 0 || o.Account.AvailableMinor < checked(WorkingCashFloor(o) + cost)) return false;

        var output = Inventory(o, e.OutputId);
        long stored = o.Inventories.Sum(inv => Free(inv, recipe.OutputItem));
        long approach = RouteTicks(o, o.Participant.Position, output.Position);
        if (approach >= Unreachable) return false;
        long earlySale = checked(cycle + approach + HandlingTicks(o, recipe.OutputQuantity * Volume(o, recipe.OutputItem)) + o.Map.TradeWindowTicks);
        long unsold = recipe.OutputQuantity, proceeds = 0, saleTicks = earlySale;
        foreach (var offer in o.CapitalOffers.Where(a => a.ItemId == recipe.OutputItem && a.RemainingQuantity > 0)
                     .OrderByDescending(a => a.UnitPriceMinor).ThenBy(a => a.Id))
        {
            long travel = RouteTicks(o, output.Position, offer.Position);
            if (travel >= Unreachable || offer.ExpiresAtTick is long expiry && expiry < o.Tick + saleTicks + travel)
                continue;
            long existing = Math.Min(stored, offer.RemainingQuantity);
            stored -= existing;
            long sell = Math.Min(unsold, offer.RemainingQuantity - existing);
            if (sell == 0) continue;
            saleTicks = checked(saleTicks + travel);
            proceeds = checked(proceeds + sell * offer.UnitPriceMinor);
            unsold -= sell;
            if (unsold == 0) break;
        }
        return proceeds > checked(cost + (saleTicks - cycle) * _state.Settings.BaseWageMinor);
    }

    private static long RouteTicks(ControllerObservation o, Cell from, Cell to) =>
        Distance(o.Map, from, to) < 0 ? Unreachable : TravelTicks(o, from, to);

    private static long HandlingTicks(ControllerObservation o, long volume)
    {
        long rate = o.Fleet is null ? o.Economics?.Handling.PersonalVolumePerTick ?? 10000 : 10;
        return (volume + rate - 1) / rate + 1;
    }

    private long PlannedQuantity(long capacity, long eta, long perBatch, long stock, long cycle)
    {
        long batches = 2 + (eta + _state.Settings.DecisionIntervalTicks) / cycle;
        return Math.Min(capacity, Math.Max(perBatch, batches * perBatch - stock));
    }

    private static PlanStep StockTransfer(ControllerInventory from, ControllerInventory to, string item, long quantity) =>
        new(new(ActionKind.Transfer, Source: from.Id, Destination: to.Id, ItemId: item, Quantity: quantity));
}
