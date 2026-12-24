using System.Collections.Immutable;

namespace Simulation.Core;

public sealed record WeightedWage(Int128 WeightedMinor, long Weight)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Int128? WeightedPer100Minor { get; init; }
}
public sealed record VacancyOffer(EmploymentGroupId Group, ParticipantId Owner, EmploymentRole Role,
    int Vacancies, long AttractionWageMinor, long CurrentWageMinor, long? PendingWageMinor);
public sealed record PublicLabor(WeightedWage EmployedRate, WeightedWage VacancyRate, ImmutableArray<VacancyOffer> Offers);
public sealed record ParticipantCapital(ParticipantId Actor, long CapitalMinor, long Employed, string PreferenceItem);
public sealed record CapitalBreakdown(long MoneyMinor, long StockMinor, long WorkInProgressMinor,
    long LandMinor, long BuildingsMinor, long EquipmentMinor, long LiabilitiesMinor)
{
    public long TotalMinor => checked(MoneyMinor + StockMinor + WorkInProgressMinor + LandMinor + BuildingsMinor + EquipmentMinor - LiabilitiesMinor);
}
public sealed record CityThreshold(long CapitalMinor, long Population, int ActiveProductions);
public sealed record CityProgression(int ConfirmationTicks = 30, CityThreshold? Settlement = null,
    CityThreshold? SmallTown = null, CityThreshold? DevelopedTown = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ImmutableArray<CityThreshold> Thresholds => [Settlement ?? new(150000, 25, 1), SmallTown ?? new(400000, 40, 3), DevelopedTown ?? new(1000000, 80, 6)];
    public void Validate()
    {
        if (ConfirmationTicks is < 1 or > 100000) throw new ArgumentException("Invalid city confirmation period");
        var old = new CityThreshold(0, 0, 0);
        foreach (var level in Thresholds)
        {
            if (level.CapitalMinor < old.CapitalMinor || level.Population < old.Population || level.ActiveProductions < old.ActiveProductions)
                throw new ArgumentException("City thresholds must be nonnegative and ordered");
            old = level;
        }
    }
}
public sealed record CityStageState(int Stage = 0, int Candidate = 0, long SinceTick = 0);
public sealed record CityEconomy(string ValuationVersion, ImmutableArray<ParticipantCapital> Participants,
    long CapitalMinor, long MunicipalMinor, long Population, long Employed, long Unemployed, int ActiveProductions,
    int Stage, long PeriodStartTick, long PeriodEndTick, long GrossOutputMinor, long CapitalDeliveredQuantity,
    long CapitalContractedQuantity, long CapitalContractDeliveredQuantity, PublicLabor Labor);

public sealed partial class SimulationEngine
{
    private CityStageState _cityStage = new();
    private CityProgression CityRules => EconomyRules.City ?? new();

    /// <summary>Same public totals for all controllers. No foreign cash, stock, escrow IDs or secret terms.</summary>
    public CityEconomy PublicEconomy()
    {
        var headcounts = EmploymentGroups().GroupBy(g => g.Owner).ToDictionary(g => g.Key, g => g.Sum(v => (long)v.Headcount));
        var participants = _actors.Keys.Order().Select(id => new ParticipantCapital(new(id), CapitalOf(new(id)).TotalMinor,
            headcounts.GetValueOrDefault(id), _config.Participants.Single(p => p.Id == id).PublicPreferenceItem)).ToImmutableArray();
        long municipal = checked(_economy.Accounts[_treasury].Balance+BillingReceivable(0));
        long start = _config.CapitalDemand is { } demand ? Tick / demand.PeriodTicks * demand.PeriodTicks : 0;
        long end = _config.CapitalDemand is { } settings ? Math.Min(_config.MaxTicks, checked(start + settings.PeriodTicks)) : _config.MaxTicks;
        // The latest completed production period is distinct from current-period receipts.
        var last = _demandPeriods.LastOrDefault();
        long gross = last?.GrossOutputBaseMinor ?? _flows.Values.Sum(f => checked((f.Harvested + f.Produced) * _items[f.Id].BasePriceMinor));
        long delivered = PeriodReceipts("CapitalSaleSettled",start).Sum(e => e.Quantity);
        var contracts = _deliveryContracts.Where(c => c.CapitalOfferId != 0 && c.CreatedTick > start && c.CreatedTick <= Tick).ToArray();
        long contractDelivered = PeriodReceipts("DeliveryReceived",start).Where(e =>
            _deliveryContracts.Any(c => c.Id == e.EntityId && c.CapitalOfferId != 0)).Sum(e => e.Quantity);
        return new("capital-reference-v1", participants, checked(participants.Sum(p => p.CapitalMinor) + municipal), municipal,
            _population, checked(_population - FreeResidents), FreeResidents,
            _enterprises.Values.Count(e => UnitsFor(e.Definition.Id).Any(w=>w.Enabled && w.Group.Headcount>0)), _cityStage.Stage,
            start, end, gross, checked(delivered + contractDelivered), contracts.Sum(c => c.Quantity), contractDelivered, LaborSummary());
    }

    /// <summary>Only the owner may request a breakdown; public ranking exposes the total alone.</summary>
    public CapitalBreakdown CapitalOf(ParticipantId actor, IReadOnlyDictionary<string,long>? prices = null)
    {
        // Одна и та же оценка для игрового баланса и исследования в постоянных ценах.
        long Price(string id) => prices == null ? _items[id].BasePriceMinor : prices[id];
        if (!_actors.TryGetValue(actor.Value, out var owner)) throw new ArgumentException("Participant not available");
        long money = checked(_economy.Accounts[owner.Account].Balance+ServiceEscrow(actor.Value));
        foreach (var pickup in _marketAllocations.Where(p => p.Buyer == actor))
            money = checked(money + _economy.Accounts[pickup.EscrowAccount.Value].Balance);
        foreach (var contract in _deliveryContracts)
        {
            if (contract.Buyer == actor) money = checked(money + _economy.Accounts[contract.EscrowAccount.Value].Balance);
            if (contract.Supplier == actor) money = checked(money + _economy.Accounts[contract.BondAccount.Value].Balance);
        }
        long stock = _economy.Inventories.Values.Where(i => i.Owner == actor.Value)
            .Sum(i => checked(i.Stock.Sum(s => checked(s.Value * Price(s.Key)))+i.Overflow.Values.Sum(l=>checked(l.Quantity*Price(l.ItemId)))));
        stock=checked(stock+ServiceCargoAsset(actor.Value, prices));
        long wip = ProductionUnits().Where(e => e.Definition.OwnerId == actor.Value && e.Batch is not null)
            .Sum(e => e.Batch!.Inputs.Sum(i=>checked(i.Quantity*Price(i.ItemId))));
        wip=checked(wip+_storageConstruction.Values.Where(c=>c.Owner==actor.Value).Sum(c=>checked(c.PaidMinor+c.Materials.Sum(m=>checked(m.Quantity*Price(m.ItemId))))));
        wip=checked(wip+_workshopInstallations.Values.Where(w=>_enterprises[w.Enterprise.Value].Definition.OwnerId==actor.Value).Sum(w=>checked(w.PriceMinor+w.Materials.Sum(m=>checked(m.Quantity*Price(m.ItemId))))));
        long land = checked(_plots.Values.Where(p => p.Owner == actor.Value).Sum(p => p.Definition.PriceMinor) + _resources.Values.Where(r=>r.Owner==actor.Value).Sum(r=>r.Rules.PurchasePriceMinor));
        long buildings = _buildings.Values.Where(b => b.Owner == actor.Value&&!Demolished(b.Id)).Sum(b => b.Type.Levels.Where(l => l.Level <= b.Level)
            .Sum(l => checked(l.PriceMinor + l.Materials.Sum(m => checked(m.Quantity * Price(m.ItemId))))));
        buildings=checked(buildings+_additionalWorkshops.Values.Where(e=>e.Definition.OwnerId==actor.Value&&!Demolished(ProductionParent(e.Definition.Id))).Sum(e=>{var o=_buildings[ProductionParent(e.Definition.Id)].Type.WorkshopOutfit!;return checked(o.PriceMinor+o.Materials.Sum(m=>checked(m.Quantity*Price(m.ItemId))));}));
        long equipment = _equipment.Values.Where(e => e.Owner == actor.Value && !MobileMachine(e.Id))
            .Sum(e => e.Type.Levels.Where(l => l.Level <= e.Level).Sum(l => l.PriceMinor));
        foreach (var logistics in _logistics.Values.Where(l => l.Owner == actor.Value && l.VehicleId==0))
            equipment = checked(equipment + Logistics.PurchasePriceMinor + (logistics.Level > 1 && Logistics.Upgrade is { } upgrade
                ? checked(upgrade.PriceMinor + upgrade.Materials.Sum(m => checked(m.Quantity * Price(m.ItemId)))) : 0));
        if (_handcarts.ContainsKey(actor.Value)) equipment = checked(equipment + EconomyRules.EnterpriseSupply!.CartPriceMinor);
        equipment=checked(equipment+_vehicles.Values.Where(v=>v.Owner==actor).Sum(v=>Model(v.ModelId).PriceMinor+VehicleKitInvestment(v.Id, prices)));
        buildings=checked(buildings+_platforms.Values.Where(p=>p.Group.Owner==actor.Value&&!Demolished(p.Building)).Sum(p=>Fleet!.Platforms.Where(u=>u.Level<=p.Level||p.Installation?.Level==u.Level).Sum(u=>checked(u.PriceMinor+u.Materials.Sum(m=>m.Quantity*Price(m.ItemId))))));
        // Current contracts are fully funded. Unrecognised promises and contingent fines are not debt/assets.
        buildings=checked(buildings+RoadCapital(actor, prices));
        return new(checked(money+BillingReceivable(actor.Value)), stock, wip, land, buildings, equipment, BillingDebt(actor.Value));
    }

    private PublicLabor LaborSummary()
    {
        var groups = LaborWorkplaces();
        long employed = groups.Sum(w => (long)w.Group.Headcount);
        Int128 wages = groups.Aggregate((Int128)0, (sum, w) => sum + (Int128)w.Group.Headcount * w.Group.Wage);
        // Старые наблюдения публиковали все физические места, даже сверх штата рецепта.
        var funded = FundedCapacity(PriorityOrder(groups), true, EconomyRules.Workshops?.StaffLimit.HasValue == true, out _);
        var offers = new List<VacancyOffer>();
        foreach (var workplace in groups)
        {
            var g = workplace.Group;
            int vacancies = funded.GetValueOrDefault(g.Id) - g.Headcount;
            if (vacancies > 0) offers.Add(new(new(g.Id), new(g.Owner), g.Role, vacancies, g.AttractionWage, g.Wage, g.PendingWage));
        }
        var workshops = EconomyRules.Workshops;
        var paid = new WeightedWage(wages, employed);
        var vacanciesRate = new WeightedWage(offers.Aggregate((Int128)0, (sum, o) => sum + (Int128)o.Vacancies * o.AttractionWageMinor),
            offers.Sum(o => (long)o.Vacancies));
        if (workshops?.CyclePercent is not null)
        {
            paid = paid with { WeightedPer100Minor = groups.Aggregate((Int128)0, (sum, w) => sum +
                (Int128)w.Group.Headcount * WorkshopRules.MarketRate(workshops, w.Group.Role, w.Group.Wage)) };
            vacanciesRate = vacanciesRate with { WeightedPer100Minor = offers.Aggregate((Int128)0, (sum, o) => sum +
                (Int128)o.Vacancies * WorkshopRules.MarketRate(workshops, o.Role, o.AttractionWageMinor)) };
        }
        return new(paid, vacanciesRate, [.. offers.OrderBy(o => o.Group.Value)]);
    }

    private void AdvanceCityStage()
    {
        long capital = checked(_actors.Keys.Sum(id => CapitalOf(new(id)).TotalMinor) + _economy.Accounts[_treasury].Balance + BillingReceivable(0));
        int active = _enterprises.Values.Count(e => UnitsFor(e.Definition.Id).Any(w=>w.Enabled && w.Group.Headcount>0));
        int candidate = 0;
        foreach (var threshold in CityRules.Thresholds)
            if (capital >= threshold.CapitalMinor && _population >= threshold.Population && active >= threshold.ActiveProductions) ++candidate;
            else break;
        var previous = _cityStage;
        if (candidate == _cityStage.Stage)
        {
            if (candidate != _cityStage.Candidate) _cityStage = new(candidate, candidate, Tick);
        }
        else
        {
            if (candidate != _cityStage.Candidate) _cityStage = _cityStage with { Candidate = candidate, SinceTick = Tick };
            if (Tick - _cityStage.SinceTick + 1 >= CityRules.ConfirmationTicks) _cityStage = new(candidate, candidate, Tick);
        }
        if (_cityStage != previous) Emit("CityStageUpdated", entity: _cityStage.Stage, quantity: _cityStage.Candidate);
    }
    private IEnumerable<SimulationEvent> PeriodReceipts(string type,long start)
    {
        var receipts = EventsOfType(type);
        for (int i = receipts.Count - 1; i >= 0 && receipts[i].Tick > start; --i) yield return receipts[i];
    }

    private void ValidateCityStage()
    {
        var last = EventsOfType("CityStageUpdated").LastOrDefault();
        if (last is null ? _cityStage != new CityStageState() :
            _cityStage.Stage != last.EntityId || _cityStage.Candidate != last.Quantity || _cityStage.SinceTick != last.Tick)
            throw new CheckpointException("InvalidCityStageJournal");
    }
}
