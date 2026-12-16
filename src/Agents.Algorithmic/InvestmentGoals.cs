using Simulation.Core;

namespace Agents.Algorithmic;

public sealed record InvestmentAim(string Kind, long Building, int Level, string Asset, Cell Site, long ReviewTick);

public sealed partial class AlgorithmicController
{
    private sealed record InvestmentOption(InvestmentAim Aim, long Capital, long Benefit, long Ticks, long Cash,
        Candidate? Step, string Reason)
    {
        public long Net => Benefit - Capital;
    }

    private static void ValidateInvestment(InvestmentAim? aim, bool enabled)
    {
        if (aim is null) return;
        if (!enabled || aim.Building <= 0 || aim.Level is < 1 or > 5 || aim.Asset is null or { Length: > 80 } ||
            aim.ReviewTick < 0 || aim.Kind is not ("DevelopEnterprise" or "BuyStrategicEquipment" or "BuyStrategicTransport"))
            throw new CheckpointException("InvalidInvestmentAim");
    }

    private long OperatingReserve(ControllerObservation o)
    {
        var settings = _state.Settings;
        long payroll = o.EmploymentGroups.Where(g => g.Ready).Sum(g =>
            Math.Max(g.Headcount, g.Role == EmploymentRole.Production ? 1 : 0) *
            Math.Max(g.WageMinor, g.PendingWageMinor ?? g.WageMinor));
        long service = o.Enterprises.SelectMany(ProductionWorkplaces).Where(l => l.Unit.Enabled || l.Unit.BatchId != 0)
            .Sum(l => o.Economics?.Workshops?.ServiceMinorPerFullTick ?? 0);
        long bills = (o.PersonalAccount?.DebtMinor ?? 0) + (o.PersonalAccount?.AccruedMinor ?? 0);
        return checked(Math.Max(settings.CashReserveMinor, (payroll + service) * settings.WageReviewTicks) + bills);
    }

    private bool StrategicSpendAllowed(ControllerObservation o, Candidate candidate)
    {
        long spend = 0;
        foreach (var action in candidate.Steps.Select(s => s.Action))
        {
            if (action.Kind == ActionKind.BuyVehicle)
            {
                var listing = o.Fleet?.Stock.FirstOrDefault(l => l.Id == action.VehicleId);
                if (listing is null) return false;
                spend += o.Fleet!.Models.Single(m => m.Id == listing.ModelId).PriceMinor;
            }
            if (action.Kind == ActionKind.BuyResource)
                spend += o.Resources.Single(r => r.Position == action.Target).PurchasePriceMinor;
            if (action.Kind == ActionKind.BuyImport)
            {
                var stock = o.ProductionContent?.Imports.SingleOrDefault(i => i.ItemId == action.ItemId);
                if (stock is null || stock.Remaining < action.Quantity) return false;
                spend += action.Quantity * o.ProductionContent!.Rules.Imports.Single(i => i.ItemId == action.ItemId).UnitPriceMinor;
            }
            if (action.Kind == ActionKind.BuyExpansionLand)
            {
                var plot = o.Plots.SingleOrDefault(p => p.Id == action.Plot);
                if (plot is null || plot.OwnerId is not null) return false;
                spend += ParcelPrice(o, plot);
            }
            if (action.Kind == ActionKind.UpgradeBuilding)
            {
                var building = o.Buildings.SingleOrDefault(b => b.Id == action.Building);
                if (building is null || action.Quantity != building.Level + 1) return false;
                spend += o.BuildingTypes.Single(t => t.Id == building.TypeId).Levels.Single(l => l.Level == action.Quantity).PriceMinor;
            }
        }
        return !HasObligations(o) && o.Account.AvailableMinor >= spend + OperatingReserve(o);
    }

    private IEnumerable<Candidate> InvestmentCandidates(ControllerObservation o, bool updateInvestment)
    {
        if (!UsesStrategicMedium || o.Development is not { } development || o.Enterprises.IsEmpty) yield break;
        long reserve = OperatingReserve(o);
        long horizon = development.Rules.QuestReviewTicks;
        var options = o.Buildings.Where(b => b.Kind == BuildingKind.Production)
            .SelectMany(b => ExpansionInvestment(o, b, horizon))
            .Concat(MechanizationInvestments(o, horizon)).ToArray();

        foreach (var option in options)
            ResearchObserver?.Invoke(new(o.Tick, Actor.Value, option.Net > 0 ? "InvestmentQuote" : "NotGenerated",
                option.Aim.Kind, option.Reason, Building: option.Aim.Building, Actual: o.Account.AvailableMinor,
                Required: option.Cash + reserve, Forecast: new(option.Aim.Kind, option.Ticks, option.Net,
                    option.Capital, reserve, 0, 0, 1, option.Reason)));
        if (ResearchObserver is not null)
            foreach (var building in o.Buildings.Where(b => b.Kind == BuildingKind.Production))
            {
                var next = o.BuildingTypes.Single(t => t.Id == building.TypeId).Levels.SingleOrDefault(l => l.Level == building.Level + 1);
                if (next is null) continue;
                long xp = development.Experience.Single(x => x.Industry == building.TypeId).Total;
                long threshold = development.Rules.ExpansionThreshold(building.TypeId, next.Level);
                if (xp < threshold)
                    ResearchObserver(new(o.Tick, Actor.Value, "InvestmentPrerequisite", "DevelopEnterprise",
                        "IndustryExperience", Building: building.Id.Value, Actual: xp, Required: threshold));
            }

        var current = _state.Investment;
        var strategy = _state.Settings.Reference;
        bool directed = strategy is { Target: not "economic" };
        var viable = options.Where(x => ResearchWeight(x.Aim.Kind) > 0 &&
            (strategy is null || o.Enterprises.Any(e => e.Id.Value == x.Aim.Building && e.CompletedBatches >= strategy.StableBatches)) &&
            (directed ? x.Aim.Kind == strategy!.Target && (x.Step is not null || x.Reason == "PrepareIndustryExperience")
                      : x.Net > 0 && x.Ticks < horizon)).ToArray();
        // При кратком исчезновении заявки сохраняем цель до срока пересмотра.
        var retained = viable.FirstOrDefault(x => x.Aim == (current is null ? null : current with { ReviewTick = 0 }));
        var best = viable.OrderByDescending(x => (Int128)x.Net * ResearchWeight(x.Aim.Kind)).ThenBy(x => x.Ticks).ThenBy(x => x.Aim.Building)
            .ThenBy(x => x.Aim.Asset, StringComparer.Ordinal).FirstOrDefault();
        var chosen = current is not null && o.Tick < current.ReviewTick ? retained : best;
        bool waiting = chosen is null && current is not null && o.Tick < current.ReviewTick &&
            options.Any(x => x.Aim == (current with { ReviewTick = 0 }) && x.Reason == "NoReachablePaidDemand");
        if (updateInvestment) _state = _state with { Investment = waiting ? current : chosen is null ? null : chosen.Aim with
            { ReviewTick = current is not null && retained == chosen && o.Tick < current.ReviewTick
                ? current.ReviewTick : o.Tick + _state.Settings.WageReviewTicks } };

        foreach (long building in development.Preparing)
            if (chosen?.Aim.Building != building || HasObligations(o) || o.Account.AvailableMinor < chosen.Cash + reserve)
                yield return One("ReleaseExpansion", "ResumeOperatingBusiness", 410000,
                    new(ActionKind.CancelExpansionPreparation, Building: new(building)));

        if (chosen is null || HasObligations(o)) yield break;
        if (chosen.Aim.Kind == "DevelopEnterprise" && chosen.Reason == "PrepareIndustryExperience")
            foreach (var progress in ExperienceCandidates(o, new(chosen.Aim.Building)))
                yield return progress;
        long required = Math.Max(chosen.Cash + reserve, strategy?.InvestmentCapitalMinor ?? 0);
        if (required <= o.Account.AvailableMinor && chosen.Step is { } step)
        {
            yield return directed ? step with { Score = 10000000 } : step;
            yield break;
        }
        if (required > o.Account.AvailableMinor)
            foreach (var income in Candidates(o).Where(c => c.Goal == "HarvestForSale"))
                yield return income with { Goal = "SaveForInvestment", Score = income.Score + 60000 };
    }

    private IEnumerable<InvestmentOption> ExpansionInvestment(ControllerObservation o, ControllerBuilding b, long horizon)
    {
        var d = o.Development!;
        var e = o.Enterprises.Single(e => e.Id.Value == b.Id.Value);
        var type = o.BuildingTypes.Single(t => t.Id == b.TypeId);
        var next = type.Levels.SingleOrDefault(l => l.Level == b.Level + 1);
        if (next is null || next.Level > (_state.Settings.Reference?.MaximumLevel ?? 5) || d.Projects.Any(p => p.BuildingId == b.Id.Value) || e.ReasonCode == "PreparingDemolition") yield break;
        var aim = new InvestmentAim("DevelopEnterprise", b.Id.Value, next.Level, b.TypeId, b.Position, 0);
        var input = Inventory(o, b.InputId);
        var face = FacingOf(d, b.Position);
        var plots = next.Footprint.Select(c => IndustrialParcels.Place(b.Position, face.X, face.Z, c.X, c.Z))
            .Select(c => o.Plots.SingleOrDefault(p => p.Position == c)).ToArray();
        if (plots.Any(p => p is null || p.IsCorridor || p.IsShopSite || p.OwnerId is { } owner && owner != Actor ||
            p.ReservedBy is { } reserved && reserved != Actor || p.BuildingId is { } occupied && occupied != b.Id ||
            p.ExpansionFor is { } claimed && claimed != b.Id.Value))
        {
            yield return new(aim, next.PriceMinor, 0, 0, next.PriceMinor, null, "UnusableFootprint");
            yield break;
        }
        var land = plots.OfType<PlotView>().Where(p => p.OwnerId is null).ToArray();
        if (land.Length > 0 && o.Economics?.IndustrialParcels is { Version: 1 })
        {
            yield return new(aim, next.PriceMinor, 0, 0, next.PriceMinor, null, "UnownedIndustrialParcel");
            yield break;
        }
        if (plots.OfType<PlotView>().Any(p => !b.Footprint.Contains(p.Position) &&
            o.Inventories.Any(i => i.Position == p.Position && i.Id != o.Participant.InventoryId && i.OccupiedVolume + i.ReservedCapacity > 0)))
        {
            yield return new(aim, next.PriceMinor, 0, 0, next.PriceMinor, null, "ExpansionGroundOccupied");
            yield break;
        }

        long materialValue = next.Materials.Sum(m => m.Quantity * BasePrice(o, m.ItemId));
        long imports = next.Materials.Sum(m => Math.Max(0, m.Quantity - o.Inventories.Sum(i => Free(i, m.ItemId))) *
            (o.ProductionContent?.Rules.Imports.FirstOrDefault(i => i.ItemId == m.ItemId)?.UnitPriceMinor ?? 0));
        long cash = next.PriceMinor + land.Sum(p => ParcelPrice(o, p)) + imports;
        long xp = d.Experience.Single(x => x.Industry == b.TypeId).Total;
        long missingXp = Math.Max(0, d.Rules.ExpansionThreshold(b.TypeId, next.Level) - xp);
        long eta = next.ConstructionTicks;
        var recipe = o.Map.Recipes.Single(r => r.Id == e.RecipeId);
        var current = ProductionWorkplaces(e).ToArray();
        if (current.Length == 0) yield break;
        var crew = o.EmploymentGroups.Single(g => g.Id == current[0].Group);
        int staff = Math.Max(1, crew.Headcount);
        long cycle = ProductionTicks(o, recipe, staff);
        var product = d.Rules.Industries.Single(i => i.Id == b.TypeId).Products.FirstOrDefault(p => p.RecipeId == recipe.Id);
        if (missingXp > 0) eta += product is null ? horizon : ((missingXp + product.XpPerUnit * recipe.OutputQuantity - 1) /
            (product.XpPerUnit * recipe.OutputQuantity)) * cycle;

        var outfit = type.WorkshopOutfit;
        int added = next.WorkshopSlots - current.Length - e.Installations.Length;
        bool canStaff = o.Unemployed >= recipe.MinimumStaff && added > 0 && outfit is not null;
        long outfitValue = canStaff ? outfit!.PriceMinor + outfit.Materials.Sum(m => m.Quantity * BasePrice(o, m.ItemId)) : 0;
        long capital = cash - imports + Math.Max(materialValue, imports) + outfitValue;
        if (canStaff && _state.Settings.Reference?.Target != "DevelopEnterprise") cash += outfit!.PriceMinor;
        if (!Reachable(o, b.Position))
        {
            yield return new(aim, capital, 0, eta, cash, null, "UnreachableEnterprise");
            yield break;
        }
        long currentCapacity = Math.Max(1, current.Length) * Math.Max(0, horizon - eta) / cycle;
        var demand = FundedDemand(o, recipe.OutputItem, b.Position, horizon);
        long additional = canStaff ? Math.Min(Math.Max(0, demand.Quantity / recipe.OutputQuantity - currentCapacity),
            Math.Max(0, horizon - eta - outfit!.Ticks) / ProductionTicks(o, recipe, recipe.MinimumStaff)) : 0;
        var additionalCrew = crew with { WageMinor = Math.Max(next.WageMinor, _state.Settings.BaseWageMinor), PendingWageMinor = null };
        long extraMargin = recipe.OutputQuantity * demand.Price -
            ProductionBatchCost(o, recipe, additionalCrew, recipe.MinimumStaff, ProductionTicks(o, recipe, recipe.MinimumStaff));
        long benefit = additional * Math.Max(0, extraMargin);
        long oversize = Math.Max(0, recipe.OutputQuantity - Carrier(o).Capacity / Volume(o, recipe.OutputItem));
        // Дополнительное место само по себе не даёт выручку. Учитываем только оплачиваемый выпуск.
        if (oversize > 0 || !InputsAvailable(o, recipe, input)) benefit = 0;

        Candidate? step = null;
        string reason = demand.Quantity == 0 ? "NoReachablePaidDemand" :
            benefit <= capital ? "NoIncrementalPayback" : "BuildAdditionalCapacity";
        if (benefit > capital || _state.Settings.Reference?.Target == "DevelopEnterprise")
        {
            if (missingXp > 0) reason = "PrepareIndustryExperience";
            else if (land.FirstOrDefault() is { } plot)
            {
                var steps = new List<PlanStep>();
                Move(steps, o.Participant.Position, b.Position);
                steps.Add(new(new(ActionKind.BuyExpansionLand, Building: b.Id, Plot: plot.Id)));
                step = new(aim.Kind, "AcquireExpansionLand", 385000, steps.ToArray());
            }
            else if (next.Materials.Any(m => Free(input, m.ItemId) < m.Quantity))
            {
                step = StageInvestmentMaterial(o, aim, input, next.Materials);
                if (step is null) { reason = "MaterialUnavailable"; benefit = 0; }
            }
            else if (e.Installations.Length == 0)
            {
                if (!d.Preparing.Contains(b.Id.Value) && current.Any(l => l.Unit.Enabled || l.Unit.BatchId != 0))
                    step = One(aim.Kind, "DrainWorkshops", 385000, new(ActionKind.PrepareEnterpriseExpansion, Building: b.Id));
                else if (current.All(l => !l.Unit.Enabled && l.Unit.BatchId == 0))
                {
                    var steps = new List<PlanStep>();
                    Move(steps, o.Participant.Position, b.Position);
                    steps.Add(new(new(ActionKind.UpgradeBuilding, Building: b.Id, Quantity: next.Level)));
                    step = new(aim.Kind, "ConstructLevel:" + next.Level, 385000, steps.ToArray());
                }
            }
        }
        yield return new(aim, capital, benefit, eta, cash, step, reason);
    }

    private long ProductionTicks(ControllerObservation o, RecipeDefinition recipe, int staff)
    {
        if (o.Economics?.Workshops is null) return Math.Max(1, recipe.FullStaffTicks);
        long rate = Math.Max(1, o.Economics!.Workshops!.Productivity(staff, recipe));
        return Math.Max(1, (recipe.FullStaffTicks * 100 + rate - 1) / rate);
    }

    private bool InputsAvailable(ControllerObservation o, RecipeDefinition recipe, ControllerInventory input) =>
        recipe.Ingredients.All(i => Free(input, i.ItemId) >= i.Quantity ||
            o.Inventories.Any(store => Free(store, i.ItemId) >= i.Quantity && Reachable(o, store.Position)) ||
            o.Map.ResourceNodes.Any(n => n.ItemId == i.ItemId && AvailableResource(o, n, i.Quantity) && Reachable(o, n.Position)) ||
            o.ProductionContent?.Imports.Any(m => m.ItemId == i.ItemId && m.Remaining >= i.Quantity) == true);

    private (long Quantity, long Price) FundedDemand(ControllerObservation o, string item, Cell source, long horizon)
    {
        var bids = o.CapitalOffers.Where(a => a.ItemId == item && a.RemainingQuantity > 0 &&
            Reachable(o, a.Position) && Distance(o.Map, source, a.Position) >= 0 &&
            (a.ExpiresAtTick is null || a.ExpiresAtTick >= o.Tick + TravelTicks(o, source, a.Position) + o.Map.TradeWindowTicks))
            .Select(a => (a.RemainingQuantity, a.UnitPriceMinor));
        var contracts = o.OwnDeliveryContracts.Where(c => c.Supplier == Actor && c.ItemId == item && c.ClosedTick is null &&
            c.DeadlineTick > o.Tick + Math.Min(horizon, TravelTicks(o, source, c.Position)))
            .Select(c => (RemainingQuantity: c.UnprovidedQuantity, c.UnitPriceMinor));
        var demand = bids.Concat(contracts).Where(b => b.RemainingQuantity > 0).ToArray();
        long quantity = demand.Sum(b => b.RemainingQuantity);
        return quantity == 0 ? (0, 0) : (quantity, demand.Sum(b => b.RemainingQuantity * b.UnitPriceMinor) / quantity);
    }

    private IEnumerable<Candidate> ExperienceCandidates(ControllerObservation o, EnterpriseId enterprise)
    {
        var e = o.Enterprises.Single(e => e.Id == enterprise);
        var recipe = o.Map.Recipes.Single(r => r.Id == e.RecipeId);
        if (FundedDemand(o, recipe.OutputItem, Inventory(o, e.OutputId).Position, _state.Settings.WageReviewTicks).Quantity < recipe.OutputQuantity)
            yield break;
        var input = Inventory(o, e.InputId);
        var carrier = Carrier(o);
        foreach (var ingredient in recipe.Ingredients.Where(i => Free(input, i.ItemId) < i.Quantity))
        {
            long quantity = Math.Min(InputTarget(o, input, recipe, ingredient) - Free(input, ingredient.ItemId),
                InputSpace(o, input, recipe, ingredient.ItemId));
            long held = Math.Min(quantity, Free(carrier, ingredient.ItemId));
            var at = o.Participant.Position;
            quantity = held > 0 ? held : Math.Min(quantity, FreeVolume(carrier) / Volume(o, ingredient.ItemId));
            var steps = held > 0 ? new List<PlanStep>() : Fetch(o with
                { Inventories = [..o.Inventories.Where(i => i.Id != input.Id)] }, ingredient.ItemId, quantity, out at);
            if (steps is null || quantity <= 0 || Distance(o.Map, at, input.Position) < 0) continue;
            Move(steps, at, input.Position);
            steps.Add(new(new(ActionKind.Transfer, Source: carrier.Id, Destination: input.Id, ItemId: ingredient.ItemId, Quantity: quantity)));
            yield return new("SupplyProduction", "ReachExpansionExperience:" + ingredient.ItemId, 225000, steps.ToArray());
        }
    }

    private Candidate? StageInvestmentMaterial(ControllerObservation o, InvestmentAim aim, ControllerInventory input,
        IEnumerable<MaterialCost> materials)
    {
        var carrier = Carrier(o);
        foreach (var material in materials.Where(m => Free(input, m.ItemId) < m.Quantity))
        {
            long quantity = Math.Min(material.Quantity - Free(input, material.ItemId),
                FreeVolume(input) / Volume(o, material.ItemId));
            long held = Math.Min(quantity, Free(carrier, material.ItemId));
            var at = o.Participant.Position;
            var steps = held > 0 ? new List<PlanStep>() : Fetch(o with
                { Inventories = [..o.Inventories.Where(i => i.Id != input.Id)] }, material.ItemId,
                quantity = Math.Min(quantity, FreeVolume(carrier) / Volume(o, material.ItemId)), out at);
            if (held > 0) quantity = held;
            if (quantity <= 0) continue;
            if (steps is null)
            {
                var imports = o.ProductionContent;
                var stock = imports?.Imports.FirstOrDefault(i => i.ItemId == material.ItemId);
                if (imports is null || stock is null || stock.Remaining == 0 || !Reachable(o, imports.Terminal)) continue;
                steps = [];
                Move(steps, o.Participant.Position, imports.Terminal);
                long ceiling = imports.Rules.Trade is { Enabled:true }
                    ? imports.Rules.Imports.Single(i => i.ItemId == material.ItemId).UnitPriceMinor : 0;
                steps.Add(new(new(ActionKind.BuyImport, ItemId: material.ItemId, Quantity: Math.Min(quantity, stock.Remaining),
                    MaximumPriceMinor: ceiling)));
            }
            else
            {
                if (Distance(o.Map, at, input.Position) < 0) continue;
                Move(steps, at, input.Position);
                steps.Add(new(new(ActionKind.Transfer, Source: carrier.Id, Destination: input.Id, ItemId: material.ItemId, Quantity: quantity)));
            }
            return new(aim.Kind, "StageExpansionMaterial:" + material.ItemId, 385000, steps.ToArray());
        }
        return null;
    }
}
