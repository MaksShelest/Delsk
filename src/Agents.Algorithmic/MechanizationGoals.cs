using Simulation.Core;

namespace Agents.Algorithmic;

public sealed partial class AlgorithmicController
{
    private IEnumerable<InvestmentOption> MechanizationInvestments(ControllerObservation o, long horizon)
    {
        if (o.Fleet is not { } fleet || fleet.OwnRequests.Length > 0 || !fleet.CatalogWaits.IsDefaultOrEmpty) yield break;
        foreach (var e in o.Enterprises.Where(e => e.CompletedBatches >= (_state.Settings.Reference?.StableBatches ?? 1)))
        {
            var recipe = o.Map.Recipes.Single(r => r.Id == e.RecipeId);
            var input = Inventory(o, e.InputId);
            var output = Inventory(o, e.OutputId);
            var demand = FundedDemand(o, recipe.OutputItem, input.Position, horizon);
            long outputBatches = demand.Quantity / recipe.OutputQuantity;
            long ownerRate = OwnerTimeValue(o, input.Position);
            foreach (var model in fleet.Models.Where(m => m.EquipmentTypeId is not null && m.EquipmentLevel == 1 &&
                o.Equipment.All(mine => mine.TypeId != m.EquipmentTypeId || mine.Deployed == false)))
            {
                var type = o.EquipmentTypes.Single(t => t.Id == model.EquipmentTypeId);
                var baseLevel = type.Levels.Single(l => l.Level == model.EquipmentLevel);
                var packed = o.Equipment.FirstOrDefault(e => e.TypeId == type.Id && e.Level == baseLevel.Level && e.Deployed == false);
                var listing = fleet.Stock.FirstOrDefault(l => l.ModelId == model.Id);
                Cell origin = packed?.Position ?? listing?.Position ?? fleet.Dealer;
                foreach (var site in o.Resources.Where(r => recipe.Uses(r.ItemId) && type.Accepts(r.ItemId) &&
                    MachineSite(o, r) && r.Stock - r.Reserved >= baseLevel.ForResource(r.ItemId).CycleQuantity)
                    .OrderBy(r => Math.Abs(r.Position.X - input.Position.X) + Math.Abs(r.Position.Z - input.Position.Z)).Take(2))
                {
                    var level = baseLevel.ForResource(site.ItemId);
                    if (!Reachable(o, packed?.Position ?? fleet.Dealer) || Distance(o.Map, origin, site.Position) < 0 ||
                        Distance(o.Map, site.Position, input.Position) < 0) continue;
                    var aim = new InvestmentAim("BuyStrategicEquipment", e.Id.Value, level.Level, model.Id, site.Position, 0);
                    long land = site.Owner == Actor ? 0 : site.PurchasePriceMinor;
                    long capital = (packed is null ? model.PriceMinor : 0) + land;
                    long payroll = level.CrewCapacity * level.WageMinor;
                    long setup = TravelTicks(o, o.Participant.Position, packed?.Position ?? fleet.Dealer) +
                        (MovementTiming.TryFreightTicks(o, origin, site.Position, model, packed?.Id.Value ?? 0) ?? horizon);
                    long quantity = Math.Min(outputBatches * recipe.Ingredients.Single(i => i.ItemId == site.ItemId).Quantity,
                        Math.Min(site.Stock - site.Reserved, Math.Max(0, horizon - setup) / level.CycleTicks * level.CycleQuantity));
                    long cycles = quantity / level.CycleQuantity;
                    long handling = o.Economics?.Handling.PersonalVolumePerTick ?? 1;
                    long transfer = (level.CycleQuantity * Volume(o, site.ItemId) + handling - 1) / handling;
                    long saved = cycles * Math.Max(0, level.CycleQuantity * o.Map.HarvestTicksPerUnit - transfer);
                    long autoGain = o.Unemployed >= level.MinimumCrew ? saved * ownerRate - cycles * payroll * level.CycleTicks : 0;
                    long personalGain = Math.Max(0, saved - cycles * level.CycleTicks) * ownerRate;
                    long benefit = Math.Max(autoGain, personalGain) - setup * ownerRate;
                    long working = autoGain > personalGain ? payroll * _state.Settings.WageReviewTicks : 0;
                    Candidate? step = packed is null ? null : DeployStrategicEquipment(o, packed, site);
                    string reason = demand.Quantity == 0 ? "NoReachablePaidDemand" :
                        benefit <= capital ? "ExtractionPayback" : listing is null ? "NoDealerStock" : "FundedExtraction";
                    if (packed is null && listing is not null)
                    {
                        var steps = new List<PlanStep>();
                        Move(steps, o.Participant.Position, fleet.Dealer);
                        steps.Add(new(new(ActionKind.BuyVehicle, VehicleId: listing.Id)));
                        step = new(aim.Kind, model.Id + ":" + site.Position, 350000, steps.ToArray());
                    }
                    yield return new(aim, capital, benefit, setup, capital + working, step, reason);
                }
            }

            if (!_state.Settings.LogisticsEnabled || o.OwnLogistics.Any(l => l.EnterpriseId == e.Id)) continue;
            var routes = new List<(Cell Source, Cell Target, string Item, long Quantity, long Until)>();
            routes.AddRange(o.OwnDeliveryContracts.Where(c => c.Supplier == Actor && c.ClosedTick is null && c.ItemId == recipe.OutputItem)
                .Select(c => (output.Position, c.Position, c.ItemId, c.UnprovidedQuantity, c.DeadlineTick)));
            foreach (var store in o.Buildings.Where(b => b.Kind is BuildingKind.Warehouse or BuildingKind.Shop))
            {
                var stock = Inventory(o, store.InputId);
                foreach (var ingredient in recipe.Ingredients)
                {
                    long quantity = Math.Min(Free(stock, ingredient.ItemId),
                        _state.Settings.Reference?.Target == "BuyStrategicTransport" ? long.MaxValue : outputBatches * ingredient.Quantity);
                    if (quantity > 0) routes.Add((stock.Position, input.Position, ingredient.ItemId, quantity, o.Tick + horizon));
                }
            }
            foreach (var model in fleet.Models.Where(m => m.EquipmentTypeId is null && !m.MaterialsOnly))
            {
                var aim = new InvestmentAim("BuyStrategicTransport", e.Id.Value, 1, model.Id, input.Position, 0);
                if (routes.Count == 0 && _state.Settings.Reference?.Target != "BuyStrategicTransport")
                {
                    ResearchObserver?.Invoke(new(o.Tick, Actor.Value, "NotGenerated", aim.Kind, "NoUsefulFreightRoute",
                        Building: e.Id.Value, Actual: o.Account.AvailableMinor, Required: model.PriceMinor + OperatingReserve(o)));
                    continue;
                }
                var existing = fleet.Vehicles.FirstOrDefault(v => v.Model.Id == model.Id && v.State != "ServiceReserved" &&
                    v.Logistics.Value == 0 && v.Vehicle.Driver == 0 && v.Vehicle.Installation is null &&
                    Inventory(o, v.Vehicle.CargoInventory).OccupiedVolume == 0 && Reachable(o, v.Position));
                var listing = fleet.Stock.FirstOrDefault(l => l.ModelId == model.Id);
                Cell origin = existing?.Position ?? listing?.Position ?? fleet.Dealer;
                long setup = TravelTicks(o, o.Participant.Position, existing?.Position ?? fleet.Dealer) +
                    (MovementTiming.TryFreightTicks(o, origin, input.Position, model) ?? horizon);
                long price = existing is null ? model.PriceMinor : 0;
                long best = 0, working = 0;
                foreach (var route in routes.Where(r => r.Quantity > 0 && r.Until > o.Tick))
                {
                    long quantity = Math.Min(route.Quantity, model.CapacityVolume / Volume(o, route.Item));
                    if (quantity <= 0 || Distance(o.Map, route.Source, route.Target) < 0) continue;
                    long driven = MovementTiming.TryFreightTicks(o, route.Source, route.Target, model) ?? horizon;
                    long back = MovementTiming.TryFreightTicks(o, route.Target, route.Source, model) ?? horizon;
                    long handlingRate = Math.Max(1, Math.Min(model.HandlingMax, o.Economics?.Handling.PersonalVolumePerTick ?? 1));
                    long manualHandling = (quantity * Volume(o, route.Item) + handlingRate - 1) / handlingRate;
                    if (fleet.BaseHandling > 0) handlingRate = fleet.LoadingRate(model, existing?.Vehicle.HandlingLevel ?? 0);
                    long handling = (quantity * Volume(o, route.Item) + handlingRate - 1) / handlingRate;
                    long trip = driven + back + handling * 2;
                    long trips = Math.Min(route.Quantity / quantity, (Math.Min(horizon, route.Until - o.Tick) - setup) / Math.Max(1, trip));
                    if (trips <= 0) continue;
                    long onFootLoads = (quantity * Volume(o, route.Item) + Carrier(o).Capacity - 1) / Carrier(o).Capacity;
                    long manual = onFootLoads * (TravelTicks(o, route.Source, route.Target) +
                        TravelTicks(o, route.Target, route.Source)) + 2 * manualHandling;
                    long toll = o.PersonalAccount?.Rules is { } billing
                        ? 2 * Distance(o.Map, route.Source, route.Target) * billing.LightIncrementMinor *
                            billing.ClassFactors.GetValueOrDefault(model.Id, 10000) / 10000 : 0;
                    long crews = trip * o.LogisticsRules.WageMinor + toll;
                    long gain = (manual * ownerRate - crews) * trips - setup * ownerRate;
                    if (gain > best) { best = gain; working = crews; }
                }

                Candidate? step = null;
                if (o.Unemployed > 0 && Reachable(o, existing?.Position ?? fleet.Dealer))
                {
                    var steps = new List<PlanStep>();
                    if (existing is not null)
                    {
                        Move(steps, o.Participant.Position, existing.Position);
                        steps.Add(new(new(ActionKind.BoardVehicle, VehicleId: existing.Vehicle.Id)));
                        Move(steps, existing.Position, input.Position);
                        steps.Add(new(new(ActionKind.LeaveVehicle, VehicleId: existing.Vehicle.Id)));
                        steps.Add(new(new(ActionKind.AssignVehicle, VehicleId: existing.Vehicle.Id, Enterprise: e.Id)));
                    }
                    else if (listing is not null)
                    {
                        Move(steps, o.Participant.Position, fleet.Dealer);
                        steps.Add(new(new(ActionKind.BuyVehicle, VehicleId: listing.Id)));
                    }
                    if (steps.Count > 0) step = new(aim.Kind, model.Id + (existing is null ? ":Purchase" : ":Assign"), 350000, steps.ToArray());
                }
                yield return new(aim, price, best, setup, price + working, step,
                    best <= price ? "FreightPayback" : step is null ? "FreightUnavailable" : "FundedFreight");
            }
        }
    }

    private Candidate? DeployStrategicEquipment(ControllerObservation o, EquipmentView machine, ResourceSiteView site)
    {
        var vehicle = o.Fleet!.Vehicles.Single(v => v.Vehicle.Id == machine.Id.Value);
        var steps = new List<PlanStep>();
        if (site.Owner != Actor)
        {
            if (!Reachable(o, site.Position)) return null;
            if (vehicle.Vehicle.Driver == Actor.Value)
                steps.Add(new(new(ActionKind.LeaveVehicle, VehicleId: machine.Id.Value)));
            Move(steps, o.Participant.Position, site.Position);
            steps.Add(new(new(ActionKind.BuyResource, Target: site.Position)));
        }
        else
        {
            if (vehicle.Vehicle.Driver == 0)
            {
                Move(steps, o.Participant.Position, machine.Position);
                steps.Add(new(new(ActionKind.BoardVehicle, VehicleId: machine.Id.Value)));
            }
            Move(steps, machine.Position, site.Position);
            steps.Add(new(new(ActionKind.PlaceEquipment, Equipment: machine.Id, ItemId: site.ItemId)));
        }
        return new("BuyStrategicEquipment", "DeployForSupply:" + site.ItemId, 350000, steps.ToArray());
    }

    private long OwnerTimeValue(ControllerObservation o, Cell source)
    {
        var carrier = Carrier(o);
        return o.Map.ResourceNodes.Where(n => AvailableResource(o, n) && Distance(o.Map, source, n.Position) >= 0)
            .GroupBy(n => n.ItemId).Select(g => g.OrderBy(n => Math.Abs(n.Position.X - source.X) +
                Math.Abs(n.Position.Z - source.Z)).First()).Select(n =>
            {
                long load = Math.Min(_state.Settings.BatchQuantity, carrier.Capacity / Volume(o, n.ItemId));
                var offer = BestOffer(o, n.ItemId, load, n.Position);
                if (offer is null) return 0L;
                load = Math.Min(load, offer.RemainingQuantity);
                long ticks = TravelTicks(o, source, n.Position) + TravelTicks(o, n.Position, offer.Position) +
                    TravelTicks(o, offer.Position, source) + o.Map.TradeWindowTicks + load * o.Map.HarvestTicksPerUnit + 2;
                return load * offer.UnitPriceMinor / Math.Max(1, ticks);
            }).DefaultIfEmpty(0).Max();
    }

    private IEnumerable<Candidate> StrategicEquipmentOperation(ControllerObservation o)
    {
        foreach (var machine in o.Equipment.Where(e => e.Deployed != false && e.CycleId == 0 && e.PersonalJobId == 0))
        {
            var type = o.EquipmentTypes.Single(t => t.Id == machine.TypeId);
            var level = type.Levels.Single(l => l.Level == machine.Level).ForResource(machine.ResourceItem ?? type.ItemId);
            var site = o.Resources.FirstOrDefault(r => r.Position == machine.Position && type.Accepts(r.ItemId));
            if (site is null) continue;
            var storage = Inventory(o, machine.StorageId);
            long need = Need(o, site.ItemId);
            bool useful = need > Free(storage, site.ItemId) && site.Stock - site.Reserved >= level.CycleQuantity &&
                FreeVolume(storage) >= level.CycleQuantity * Volume(o, site.ItemId);
            if (!useful || o.Account.AvailableMinor < OperatingReserve(o))
            {
                if (machine.Mode == EquipmentMode.Automatic)
                    yield return One("PauseExtraction", "LiquidityOrNoUsefulOutput", 245000,
                        new(ActionKind.SetEquipmentMode, Equipment: machine.Id, Mode: EquipmentMode.Off));
                continue;
            }
            long value = OwnerTimeValue(o, machine.Position);
            long saved = (level.CycleQuantity * o.Map.HarvestTicksPerUnit - level.CycleTicks) * value;
            long payroll = level.CrewCapacity * level.WageMinor;
            bool automatic = o.Unemployed + o.EmploymentGroups.Single(g => g.Id == machine.GroupId).Headcount >= level.MinimumCrew && saved > payroll * level.CycleTicks &&
                o.Account.AvailableMinor >= OperatingReserve(o) + payroll * _state.Settings.WageReviewTicks;
            if (automatic && machine.Mode != EquipmentMode.Automatic)
                yield return One("AutomateExtraction", "ReplacesManualHarvest", 225000,
                    new(ActionKind.SetEquipmentMode, Equipment: machine.Id, Mode: EquipmentMode.Automatic));
            else if (!automatic && saved > 0 && machine.Mode != EquipmentMode.Automatic && Reachable(o, machine.Position))
            {
                var steps = new List<PlanStep>();
                Move(steps, o.Participant.Position, machine.Position);
                if (machine.Mode != EquipmentMode.Personal)
                    steps.Add(new(new(ActionKind.SetEquipmentMode, Equipment: machine.Id, Mode: EquipmentMode.Personal)));
                steps.Add(new(new(ActionKind.Harvest, Equipment: machine.Id, ItemId: site.ItemId, Quantity: level.CycleQuantity)));
                yield return new("OperateExtraction", "OneUsefulCycle", 170000, steps.ToArray());
            }
        }
    }
}
