using System.Text;
using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>
/// Короткие срезы экономики для графика. Это чтение Core, не второй расчёт.
/// Строка пишется на старте, на первом тике, далее каждые 30 тиков и в конце.
/// Author: Шелестов Максим Евгеньевич.
/// </summary>
internal sealed class EconomySamples
{
    private readonly OwnerHaul? _owners;
    private readonly EconomyDiagnostics? _diagnostics;
    private readonly string _path;
    private readonly string? _commerce;
    private readonly GameSession _session;
    private readonly long? _measurementTick;
    private JsonElement? _measurement;
    private readonly Queue<(string Type, long Tick, long? Actor, string Item, long Quantity, long Amount, string Reason)> _recent = new();
    private readonly Dictionary<long, int> _built = new();
    private readonly Dictionary<long, int> _removed = new();
    private long _last = -1;
    private long _sequence;
    private long _needs,_funded,_expired,_cancelled,_purchases,_units,_collected,_turnover,_imports,_exports;
    private object Trading()
    {
        long started=0,completed=0,success=0,result=0;
        List<object>? adaptive=null,enterprise=null;
        var window=_diagnostics?.LatestWindow;
        _session.VisitControllers(c=>
        {
            if (c is Agents.Algorithmic.EntrepreneurController v && v.Memory.Market is {} m)
            {
                started+=m.Stats.Started;
                completed+=m.Stats.Completed;
                success+=m.Stats.Success;
                result+=m.Stats.TrialResult;
                if (v.Memory.Enterprise is {} ops)
                {
                    var shop=_session.Engine.RetailOf(v.Actor);
                    var own=shop?.Offers.Where(x=>x.Seller==v.Actor.Value && x.Shelf.Open).ToArray()??[];
                    var row=window?.Actors.GetValueOrDefault(v.Actor.Value);
                    (enterprise??=[]).Add(new {Actor=v.Actor.Value,ops.Stats,ops.Since,ops.Reason,ops.Goal,ops.PickupDelay,
                        Open=own.Length,Stocked=own.Count(x=>x.Units>0),Tested=ops.Evidence.Count(x=>x.Trials>0),
                        Regular=ops.Evidence.Count(x=>x.RegularAt>0 && x.Misses==0),
                        LastStall=ops.Stalls.LastOrDefault(),LastOperation=ops.Examples.LastOrDefault(),
                        ops.Supply,WindowStart=window?.StartTick,WindowEnd=window?.EndTick,row?.Elsewhere,
                        NoInputs=row?.IdleReasons.GetValueOrDefault("NoInputs"),NoBoxes=row?.IdleReasons.GetValueOrDefault("NoBoxes"),
                        NoOutputSpace=row?.IdleReasons.GetValueOrDefault("NoOutputSpace")});
                }
                if (v.Memory.Trade is {} commerce)
                    (adaptive??=[]).Add(new {Actor=v.Actor.Value,commerce.Stats,
                        ShelfSold=commerce.Goods.Sum(t=>t.SoldBefore),ShelfUnitTicks=commerce.Goods.Sum(t=>t.Stored)});
            }
        });
        return new {Enterprise=enterprise,Adaptive=adaptive,Needs=_needs,Funded=_funded,Expired=_expired,Cancelled=_cancelled,
            Purchases=_purchases,Units=_units,Collected=_collected,Turnover=_turnover,
            Imports=_imports,Exports=_exports,Started=started,Completed=completed,Success=success,Result=result};
    }
    private int _constructed, _demolished;
    public EconomySamples(string directory, GameSession session, long? measurementTick = null, OwnerHaul? owners = null, EconomyDiagnostics? diagnostics = null)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "economy-samples.jsonl");
        _session = session;
        _owners = owners;
        _diagnostics = diagnostics;
        var scenario=session.Engine.Configuration();
        if (scenario.Economy?.CommerceVersion==1)
        {
            _commerce=Path.Combine(directory,"commerce.jsonl");
            var roster=scenario.StartingSpecializationRoster?.ToDictionary(r=>r.ActorId,r=>r.IndustryId);
            // При восстановлении первый проход читает журнал с начала, как и счётчики лавки.
            File.WriteAllText(_commerce,JsonSerializer.Serialize(new {Version=1,Roster=roster},SimulationJson.Options)+"\n");
        }
        _measurementTick = measurementTick;
        if (File.Exists(_path)) File.Delete(_path);
        if (!session.Engine.WaitingForBallots) Write();
    }
    public void Maybe(bool force = false)
    {
        long tick = _session.Engine.Tick;
        if (!force && (tick == _last || _session.Engine.WaitingForBallots)) return;
        if (!force && tick != 1 && tick % 30 != 0 && tick != _measurementTick) return;
        Write();
    }
    public long LastTick => _last;
    public void Finish()
    {
        if (_session.Engine.Tick != _last) Maybe(true);
        if (_measurementTick is null) return;
        var state = _session.Engine.Inspect();
        var politics = state.Elections;
        long? victory = politics.FirstVictory?.Tick;
        long? sandbox = politics.SandboxStartedAtTick;
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(_path)!, "measurement.json"), JsonSerializer.Serialize(new
        {
            Version = 1, RequestedTick = _measurementTick, Point = _measurement,
            Final = new
            {
                state.Tick, PoliticalMode = politics.Mode, VotingPending = politics.Voting is not null,
                FirstVictoryTick = victory, SandboxStartedTick = sandbox,
                CompetitiveTicks = victory ?? state.Tick,
                SandboxTicks = sandbox is { } start ? state.Tick - start : 0
            }
        }, SimulationJson.Options));
    }

    private void Write()
    {
        var measurement = _session.Measurements?.Start() ?? default;
        var state = _session.Engine.Inspect();
        var city = _session.Engine.PublicEconomy();
        var events = _session.Engine.EventsSince(_sequence).ToArray();
        if (events.Length > 0) _sequence = events[^1].Sequence;
        if (_commerce!=null)
        {
            var rows=new StringBuilder();
            foreach (var e in events)
                if (e.Negotiation!=null || e.Type is "ProductCardChanged" or "DeliveryPacked" or "DeliveryUnloading"
                    or "KitSale" or "InstitutionPurchase" or "InstitutionImport" or "InstitutionGrant"
                    or "DeliveryReceived" or "DeliveryTax" or "DeliveryExpired" or "ShopPurchase" or "GoodsCollected" or "WholesaleSale"
                    or "WholesaleOffered" or "WholesaleAccepted" or "WholesaleExpired" or "WholesaleCancelled" or "WholesaleReserved")
                    rows.AppendLine(JsonSerializer.Serialize(e,SimulationJson.Options));
            if (rows.Length>0) File.AppendAllText(_commerce,rows.ToString());
        }
        foreach (var item in events)
        {
            switch(item.Type)
            {
                case "DemandChanged" when item.Quantity>0: _needs++; break;
                case "DemandFunded": _funded++; break;
                case "DemandExpired": _expired++; break;
                case "DemandCancelled": _cancelled++; break;
                case "WholesaleSale":
                case "ShopPurchase": _purchases++; _units+=item.Quantity; _turnover+=item.AmountMinor; break;
                case "GoodsCollected": _collected+=item.Quantity; break;
                case "ImportPurchased": _imports+=item.AmountMinor; break;
                case "CapitalSaleSettled": _exports+=item.AmountMinor; break;
            }
            if (item.Type == "BuildingConstructed")
            {
                _constructed++;
                if (item.ActorId is { } actor) _built[actor.Value] = _built.GetValueOrDefault(actor.Value) + 1;
            }
            else if (item.Type == "BuildingDemolished")
            {
                _demolished++;
                if (item.ActorId is { } actor) _removed[actor.Value] = _removed.GetValueOrDefault(actor.Value) + 1;
            }
            _recent.Enqueue((item.Type, item.Tick, item.ActorId?.Value, item.ItemId, item.Quantity, item.AmountMinor, item.ReasonCode));
            while (_recent.Count > 8) _recent.Dequeue();
        }
        long treasury = state.Accounts.Single(account => account.Kind == "Treasury").BalanceMinor;
        long? budget = state.CapitalDemand is { Periods.Length: > 0 } demand ? demand.Periods[^1].MonetaryBudgetMinor : null;
        var development = _session.Engine.InspectDevelopment()?.Grants;
        var grants = _measurementTick.HasValue ? development : null;
        var fleets = _session.Engine.InspectFleet()?.Vehicles;
        var production = state.Buildings.Where(b => b.Kind == BuildingKind.Production).ToArray();
        var line = new
        {
            Tick = state.Tick,
            Community = _session.Engine.Community(includeWindow:false),
            Trading = Trading(),
            OwnerHaul = _owners?.Summary(),
            PoliticalMode = state.Elections.Mode,
            VotingPending = state.Elections.Voting is not null,
            CityCapitalMinor = city.CapitalMinor,
            TreasuryBalanceMinor = treasury,
            ParticipantCashMinor = state.Accounts.Where(a => a.Kind == "Participant").Sum(a => a.BalanceMinor),
            WagesSinkMinor = state.Accounts.SingleOrDefault(a => a.Kind == "WagesSink")?.BalanceMinor,
            TradeTurnoverMinor = _session.Engine.ShopTurnoverMinor + state.MarketAllocations.Sum(a => a.PaidMinor) + state.DeliveryContracts.Sum(c => c.PaidMinor),
            ProductionBuildings = production.Length,
            MaximumProductionLevel = production.Select(b => b.Level).DefaultIfEmpty(0).Max(),
            IndustrialXp = grants?.Sum(g => g.Xp),
            Elections = state.Elections.Results.Length,
            Vehicles = _measurementTick.HasValue ? fleets?.Length : null,
            SeriesVersion = 2,
            MunicipalMinor = city.MunicipalMinor,
            OrderBudgetMinor = budget,
            Population = city.Population,
            Employed = city.Employed,
            Unemployed = city.Unemployed,
            FundedVacancies = city.Labor.VacancyRate.Weight,
            Vacancies = city.Labor.Offers,
            FundedJobs = _session.Engine.ResearchLabor?.Funded,
            LaborAssessedAt = _session.Engine.ResearchLabor?.Tick,
            PotentialCapacity = state.EmploymentGroups.Sum(group => (long)group.Capacity),
            ActiveProductions = city.ActiveProductions,
            Harvested = state.Flows.Sum(flow => flow.Harvested),
            Produced = state.Flows.Sum(flow => flow.Produced),
            ConstructedBuildings = _constructed,
            DemolishedBuildings = _demolished,
            ExistingBuildings = state.Buildings.Length,
            Contracts = new
            {
                Total = state.DeliveryContracts.Length,
                Fulfilled = state.DeliveryContracts.Count(contract => contract.Status == "Fulfilled"),
                Expired = state.DeliveryContracts.Count(contract => contract.Status == "Expired"),
                Active = state.DeliveryContracts.Count(contract => contract.ClosedTick is null)
            },
            Participants = state.Participants.Select(person =>
            {
                var capital = city.Participants.Single(item => item.Actor == person.Id);
                var breakdown = _session.Engine.CapitalOf(person.Id);
                var latest = _session.LatestControllerSample(person.Id.Value);
                var workshops = state.Enterprises.Where(enterprise => enterprise.OwnerId == person.Id);
                return new
                {
                    Actor = person.Id.Value,
                    CashMinor = state.Accounts.Single(account => account.Id == person.AccountId).BalanceMinor,
                    CapitalMinor = capital.CapitalMinor,
                    PropertyMinor = checked(breakdown.LandMinor + breakdown.BuildingsMinor + breakdown.EquipmentMinor),
                    Vehicles = fleets?.Count(v => v.Owner == person.Id),
                    FundedVacancies = city.Labor.Offers.Where(v => v.Owner == person.Id).Sum(v => v.Vacancies),
                    IndustrialXp = development?.Where(g => g.Owner == person.Id.Value).Sum(g => g.Xp),
                    WorkingProductions = workshops.Count(e => e.ReasonCode == "Working"),
                    NoInput = workshops.Count(e => e.ReasonCode == "NoInputs"),
                    NoOutputSpace = workshops.Count(e => e.ReasonCode == "NoOutputSpace"),
                    Busy = person.Busy,
                    IndustryExperience = grants?.Where(grant => grant.Owner == person.Id.Value)
                        .GroupBy(grant => grant.Industry).ToDictionary(group => group.Key, group => group.Sum(grant => grant.Xp)),
                    MaximumProductionLevel = production.Where(b => b.OwnerId == person.Id).Select(b => b.Level).DefaultIfEmpty(0).Max(),
                    Buildings = state.Buildings.Count(building => building.OwnerId == person.Id),
                    ProductionBuildings = state.Buildings.Count(building => building.OwnerId == person.Id && building.Kind == BuildingKind.Production),
                    StaffedProductions = state.Enterprises.Count(enterprise => enterprise.OwnerId == person.Id && enterprise.Enabled && enterprise.Staff > 0),
                    ConstructedBuildings = _built.GetValueOrDefault(person.Id.Value),
                    DemolishedBuildings = _removed.GetValueOrDefault(person.Id.Value),
                    Goal = latest?.Goal,
                    Reason = latest?.Reason
                };
            }).ToArray(),
            RecentEvents = _recent.Select(item => new { item.Type, item.Tick, item.Actor, item.Item, item.Quantity, item.Amount, item.Reason }).ToArray()
        };
        using var stream = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        string json = JsonSerializer.Serialize(line, SimulationJson.Options);
        writer.WriteLine(json);
        if (state.Tick == _measurementTick && state.Elections.Voting is null)
        {
            using var snapshot = JsonDocument.Parse(json);
            _measurement = snapshot.RootElement.Clone();
        }
        _last = state.Tick;
        _session.Measurements?.End("economy-snapshot", measurement);
    }
}
