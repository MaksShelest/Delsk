using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;

// Controlled economic comparison. Other participants vote and otherwise stay idle.
internal sealed class I6C8DEconomyStudy(ScenarioDefinition scenario, StartingDirection direction, long horizon)
{
    private static int ExportProfiles(string[] args)
    {
        if (args.Length is not (3 or 4))
            throw new ArgumentException("Usage: --export-i6c8-profiles MOBILE_PROFILE NEW_OUTPUT_DIRECTORY [PROFILE]");
        string output = Path.GetFullPath(args[2]);
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
            throw new ArgumentException("Output directory must be empty");
        var mobile = EconomyProfile.Load(args[1]);
        var basis = VNextProvincialSupportProfile.ForOrdinaryMap(mobile);
        var candidate = VNextI6C8DBalanceProfile.ForOrdinaryMap(mobile);
        Directory.CreateDirectory(output);
        string? only=args.ElementAtOrDefault(3);
        // Лаборатория запрашивает один профиль на промах кэша. Не строим
        // оставшиеся деревья рецептов и проекции, если они не понадобятся.
        var catalog=new Dictionary<string,Func<EconomyProfile>>(StringComparer.Ordinal)
        {
            ["i6c8c"]=()=>basis,
            ["i6c8d"]=()=>candidate,
            ["real-v1"]=()=>RealEconomyV1.Create(candidate),
            ["real-v1-1"]=()=>RealEconomyV11.Create(candidate),
            ["real-v1-2"]=()=>RealEconomyV12.Create(candidate),
            ["real-v1-3"]=()=>RealEconomyV13.Create(candidate),
            ["real-v1-4"]=()=>RealEconomyV14.Create(candidate),
            ["real-v1-5"]=()=>RealEconomyV15.Create(candidate),
            ["real-v1-6"]=()=>RealEconomyV16.Create(candidate),
            ["real-v1-7"]=()=>RealEconomyV17.Create(candidate),
            ["real-v1-8"]=()=>RealEconomyV18.Create(candidate),
            ["real-v1-9"]=()=>RealEconomyV19.Create(candidate),
            ["real-v1-10"]=()=>RealEconomyV110.Create(candidate),
            ["real-v1-11"]=()=>RealEconomyV111.Create(candidate),
            ["real-v1-12"]=()=>RealEconomyV112.Create(candidate),
            ["real-v1-13"]=()=>RealEconomyV113.Create(candidate),
            ["real-v1-14"]=()=>RealEconomyV114.Create(candidate),
            ["real-v1-15"]=()=>RealEconomyV115.Create(candidate),
            ["real-v1-15-trade"]=()=>TradeEconomy.Create(candidate),
            ["real-v1-23"]=()=>CapacityEconomy.Create(candidate),
            ["real-v1-23-income70"]=()=>CapacityEconomy.Create(candidate,"23-income70"),
            ["real-v1-23-city"]=()=>CapacityEconomy.Create(candidate,"23-city"),
            ["real-v1-22"]=()=>SupplyBufferEconomy.Create(candidate),
            ["real-v1-21"]=()=>DevelopmentEconomy.Create(candidate),
            ["real-v1-20"]=()=>StableCityEconomy.Create(candidate),
            ["real-v1-19"]=()=>BalancedCityEconomy.Create(candidate),
            ["real-v1-18"]=()=>GrowingCityEconomy.Create(candidate),
            ["real-v1-17"]=()=>IndustrialEconomy.Create(candidate),
            ["real-v1-17-p1"]=()=>IndustrialEconomy.Create(candidate,1),
            ["real-v1-17-p2"]=()=>IndustrialEconomy.Create(candidate,2),
            ["real-v1-17-p3"]=()=>IndustrialEconomy.Create(candidate,3),
            ["real-v1-17-h"]=()=>IndustrialEconomy.Create(candidate,4,true),
            ["real-v1-16"]=()=>LivingEconomy.Create(candidate),
            ["real-v1-15-supply"]=()=>SupplyEconomy.Create(candidate),
            ["demand"]=()=>VNextLabEconomyProfile.Create(candidate,true,false),
            ["development"]=()=>VNextLabEconomyProfile.Create(candidate,false,true),
            ["combined"]=()=>VNextLabEconomyProfile.Create(candidate,true,true)
        };
        foreach(string variant in VNextLabEconomyProfile.RebalancingVariants)
            catalog.Add(variant,()=>VNextLabEconomyProfile.Rebalance(candidate,variant));
        if (only!=null && !catalog.ContainsKey(only) && only.StartsWith("real-v1-23-",StringComparison.Ordinal) &&
            CapacityEconomy.Contains("real-economy-v1-"+only[8..]))
            catalog.Add(only,()=>CapacityEconomy.Create(candidate,only[8..]));
        if(only!=null && !catalog.ContainsKey(only))throw new ArgumentException("Unknown economy profile");
        foreach(var (name,create) in catalog)
        {
            if(only!=null && name!=only)continue;
            File.WriteAllBytes(Path.Combine(output,name+".json"),VNextSupportedProfile.Serialize(create()));
        }
        return 0;
    }

    internal static int Run(string[] args)
    {
        try
        {
            if (args[0] == "--export-i6c8-profiles") return ExportProfiles(args);
            if (args.Length != 7 || StartingSpecializations.Direction(args[3]) is not { } direction ||
                !ulong.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out ulong seed) ||
                args[5] is not ("raw" or "production") ||
                !long.TryParse(args[6], NumberStyles.None, CultureInfo.InvariantCulture, out long horizon) ||
                horizon is < 1 or > 36_000)
                throw new ArgumentException("Usage: --study-i6c8d SCENARIO PROFILE INDUSTRY SEED raw|production TICKS (1..36000)");
            var economy = EconomyProfile.Load(args[2]);
            var scenario = RunArtifacts.LoadScenario(args[1], economy);
            var balance = VNextBalanceReader.Load(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[2]))!, "balance.b1.json"));
            if (!balance.IsValid || balance.Sha256 != economy.VNext?.FullBalanceSha256)
                throw new ArgumentException("Full balance/profile mismatch");
            var resolved = OrdinaryNewGame.Resolve(scenario, economy, new(3, Seed: seed, StartingIndustry: direction.IndustryId), vnextBalance: balance.Balance);
            bool paired = args[0] == "--study-lab-economy";
            var study = new I6C8DEconomyStudy(resolved.Scenario, direction, horizon);
            if (paired)
                AutonomousRun.Configure(study.session, resolved.Scenario, "scenarios/baseline-controllers.json",
                    economics: economy, selfBallots: true, ordinary: resolved);
            return study.Run(args[5], paired);
        }
        catch (Exception e) when (e is ArgumentException or IOException or InvalidOperationException or JsonException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }

    private readonly GameSession session = new(new(scenario));
    private readonly Stopwatch timer = Stopwatch.StartNew();
    private readonly List<object> samples = [];
    private readonly Dictionary<string, long> reasons = new();
    private readonly ParticipantId actor = new(1);
    private long? startupFinished;
    private string status = "complete";
    private int trips;
    private long lastSample = -1;
    private static int Distance(Cell a, Cell b) => Math.Abs(a.X-b.X) + Math.Abs(a.Z-b.Z);
    private SimulationEngine Engine => session.Engine;
    private ParticipantObservation View => Engine.Observe(actor);
    private Cell Terminal => scenario.CapitalDemand!.Terminal;
    private long UnitVolume(string item) => scenario.Items.Single(i => i.Id == item).UnitVolume;
    private long ItemPrice(string item) => scenario.Items.Single(i => i.Id == item).BasePriceMinor;
    private RecipeDefinition Recipe => scenario.Recipes.Single(r => r.Id == direction.RecipeId);
    private InventoryId Carrier => View.Participant.InventoryId;

    private long? sputnikTick;
    private long? expansionTick;
    private long? expansionReadyTick;
    private object? expansionCost;
    private const long OperatingReserveMinor = 7_500;

    private int Run(string strategy, bool paired)
    {
        if (!paired) session.AttachControllers(scenario.Participants.Select(p => (IController)new SelfBallotController(new(p.Id))).ToArray());
        session.TickCompleted += _ =>
        {
            if (paired) MeasureAffordability();
            if (Engine.Tick % 120 == 0) Sample();
        };
        Sample();
        try
        {
            if (strategy == "production") Produce();
            else SellRaw();
        }
        catch (StudyLimitException) { }
        catch (InvalidOperationException e) { status = e.Message; }
        Sample();
        var view = View;
        var state = Engine.Inspect();
        var events = Engine.EventsSince(0).Where(e => e.ActorId == actor).ToArray();
        var cash = view.Account.Id;
        var ledger = Engine.Ledger();
        var ownLedger = ledger.Where(l => l.CreditAccount == cash || l.DebitAccount == cash).ToArray();
        object Totals(IEnumerable<LedgerRecord> records) => records.GroupBy(l => l.Reason).ToDictionary(g => g.Key, g => g.Sum(l => l.CreditAccount == cash ? l.AmountMinor : -l.AmountMinor));
        var marketPeriods = state.CapitalDemand!.Periods
            .Select(p => p.Goods.Single(g => g.ItemId == direction.OutputItem).DemandQuantity).ToArray();
        var paidSales = events.Where(e => IsSale(e.Type) && e.AmountMinor > 0).ToArray();
        var first = paidSales.FirstOrDefault();
        var product = paidSales.Where(e => e.ItemId == direction.OutputItem).ToArray();
        var raw = paidSales.Where(e => e.ItemId == direction.InputItem).ToArray();
        long inputCost = events.Where(e => e.Type == "ProductionBatchStarted").Sum(e => e.Quantity * ItemPrice(e.ItemId));
        long wages = events.Where(e => e.Type == "WagesPaid").Sum(e => e.AmountMinor);
        long energy = events.Where(e => e.Type == "EnergyPaid").Sum(e => e.AmountMinor);
        long productRevenue = product.Sum(e => e.AmountMinor);
        long rawRevenue = raw.Sum(e => e.AmountMinor);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            profile = scenario.EconomyProfileId, scenario = scenario.Id, scenario.Seed, direction.IndustryId, strategy, status,
            tick = state.Tick, firstSale = first?.Tick, firstSaleKind = first?.Type, firstSaleMinor = first?.AmountMinor, startupFinished,
            firstRawSale = raw.FirstOrDefault()?.Tick, firstProductSale = product.FirstOrDefault()?.Tick,
            productRevenueMinor = productRevenue, rawRevenueMinor = rawRevenue,
            inputBaseCostMinor = inputCost, productionWagesMinor = wages, productionEnergyMinor = energy,
            productionProfitMinor = productRevenue - inputCost - wages - energy,
            paidProductUnits = product.Sum(e => e.Quantity),
            paidProductUnitsPerActiveMinute = 60.0 * product.Sum(e => e.Quantity) / Math.Max(1, state.Tick),
            paidProductUnitsPerMinuteSinceFirstSale = product.FirstOrDefault() is { } firstProduct
                ? 60.0 * product.Sum(e => e.Quantity) / Math.Max(1, state.Tick - firstProduct.Tick + 1) : (double?)null,
            stocks = view.OwnInventories.SelectMany(i => i.Stock.Concat((i.Overflow ?? [])
                .Select(o => new StockView(o.ItemId, o.Quantity, 0))))
                .GroupBy(s => s.ItemId).ToDictionary(g => g.Key, g => g.Sum(s => s.Quantity)),
            sputnikTick, expansionTick, expansionReadyTick, expansionCost, operatingReserveMinor = OperatingReserveMinor,
            cash = view.Account, trips, commands = session.CommandTape.Length, reasons, totals = Totals(ownLedger),
            laterTotals = Totals(ownLedger.Where(l => startupFinished is null || l.Tick > startupFinished)),
            harvested = events.Where(e => e.Type == "HarvestCompleted").Sum(e => e.Quantity),
            produced = events.Where(e => e.Type == "ProductionCompleted").Sum(e => e.Quantity),
            ingredients = events.Where(e => e.Type == "ProductionBatchStarted").Sum(e => e.Quantity),
            sold = events.Where(e => IsSale(e.Type)).Sum(e => e.Quantity),
            settlement = state.Settlements.Where(s => s.Seller == actor).GroupBy(s => s.ItemId).ToDictionary(g => g.Key, g => new { units = g.Sum(s => s.Accepted), received = g.Sum(s => s.PaidMinor) }),
            workedTicks = events.Where(e => e.Type == "WagesPaid").Select(e => e.Tick).Distinct().Count(),
            orderPeriods = marketPeriods.Length, outputOrderUnits = marketPeriods.Sum(), periodsWithOutputOrders = marketPeriods.Count(n => n > 0),
            stateHash = Engine.ComputeStateHash(), seconds = timer.Elapsed.TotalSeconds, samples
        }, SimulationJson.Options));
        return status == "complete" ? 0 : 1;
    }

    private void MeasureAffordability()
    {
        // Use the time at which this can be funded as the first investment. Readiness
        // tracks the separate physical blockers exposed by the actual Core quote.
        var view = View;
        long available = view.Account.AvailableMinor;
        var model = scenario.Economy!.Fleet!.Models.Single(v => v.Id == "sputnik20");
        if (sputnikTick is null && available >= model.PriceMinor + OperatingReserveMinor)
            sputnikTick = Engine.Tick;
        if (expansionReadyTick is not null) return;
        var building = view.OwnBuildings.FirstOrDefault(b => b.TypeId == direction.IndustryId);
        if (building is null || Engine.QuoteExpansion(actor, building.Id) is not { TargetLevel: 2 } quote) return;
        long materials = quote.Materials.Sum(m => m.Quantity * ItemPrice(m.ItemId));
        long land = quote.Land.Where(l => l.Owner != actor).Sum(l => l.PriceMinor);
        long total = quote.PriceMinor + materials + land;
        long threshold = scenario.Economy!.Development!.ExpansionThreshold(direction.IndustryId, 2);
        expansionCost ??= new { quote.PriceMinor, materialBaseMinor = materials, quote.Materials, land, outfitMinor = 0, total, threshold };
        if (expansionTick is null && available >= total + OperatingReserveMinor && !quote.Blockers.Contains("IndustryTechnologyRequired"))
            expansionTick = Engine.Tick;
        if (quote.Blockers.IsEmpty && available >= quote.PriceMinor + OperatingReserveMinor)
            expansionReadyTick = Engine.Tick;
    }

    private static bool IsSale(string type) => type is "CapitalSaleSettled" or "ProvincialOutputPurchased";
    private void Sample()
    {
        if (lastSample == Engine.Tick) return;
        lastSample = Engine.Tick;
        var state = Engine.Inspect();
        var person = state.Participants.Single(p => p.Id == actor);
        var cash = state.Accounts.Single(a => a.Id == person.AccountId);
        var capital = Engine.PublicEconomy().Participants.Single(p => p.Actor == actor).CapitalMinor;
        var enterprises = state.Enterprises.Where(e => e.OwnerId == actor).ToArray();
        samples.Add(new { tick = Engine.Tick, cash.BalanceMinor, cash.AvailableMinor, capital,
            completed = enterprises.Sum(e => e.CompletedBatches), enterprise = enterprises.Select(e => new { e.Level,e.Staff,e.ReasonCode }),
            xp = Engine.DevelopmentOf(actor)?.Experience.Where(x => x.Industry == direction.IndustryId) });
    }

    private void Step()
    {
        if (Engine.Tick >= horizon) throw new StudyLimitException();
        session.Step();
    }

    private void WaitUntil(Func<bool> condition)
    {
        while (!condition()) Step();
    }

    private void Idle() => WaitUntil(() => !View.Participant.Busy);
    private string Send(GameAction action, bool required = true)
    {
        if (Engine.Tick >= horizon) throw new StudyLimitException();
        if (Engine.WaitingForBallots && !session.PumpVoting())
            throw new InvalidOperationException("ElectionWaitingForBallots");
        var id = session.Send(actor, action);
        WaitUntil(() => Engine.Result(id) is not null);
        var result = Engine.Result(id)!;
        if (result.Status == ResultStatus.Rejected)
        {
            reasons[result.ReasonCode] = reasons.GetValueOrDefault(result.ReasonCode) + 1;
            if (required) throw new InvalidOperationException($"{action.Kind}/{result.ReasonCode} at {Engine.Tick}");
        }
        return result.ReasonCode;
    }

    private void Move(Cell cell)
    {
        if (View.Participant.Position == cell) return;
        Send(new(ActionKind.MoveTo, Target: cell));
        Idle();
        if (View.Participant.Position != cell) throw new InvalidOperationException($"Did not reach {cell}");
        trips++;
    }

    private void Transfer(InventoryId source, InventoryId destination, string item, long quantity)
    {
        Send(new(ActionKind.Transfer, ItemId: item, Quantity: quantity, Source: source, Destination: destination));
        Idle();
    }

    private long Stock(InventoryId inventory, string item) =>
        View.OwnInventories.Single(i => i.Id == inventory).Stock.Where(s => s.ItemId == item).Sum(s => s.Quantity - s.Reserved);

    private void PackSupply(InventoryId supply, InventoryId ground, Cell anchor)
    {
        long capacity = scenario.Participants[0].InventoryCapacity;
        var remaining = View.OwnInventories.Single(i => i.Id == supply).Stock.ToDictionary(s => s.ItemId, s => s.Quantity);
        while (remaining.Values.Any(n => n > 0))
        {
            long free = capacity;
            var loaded = new List<(string Item,long Count)>();
            Move(Terminal);
            foreach (var item in remaining.Keys.ToArray())
            {
                long count = Math.Min(remaining[item], free / UnitVolume(item));
                if (count == 0) continue;
                Transfer(supply, Carrier, item, count);
                remaining[item] -= count;
                free -= count * UnitVolume(item);
                loaded.Add((item,count));
            }
            if (loaded.Count == 0) throw new InvalidOperationException("Supply does not fit carrier");
            Move(anchor);
            foreach (var (item,count) in loaded) Transfer(Carrier, ground, item, count);
        }
    }

    private void Produce()
    {
        var lot = scenario.Layout!.IndustrialLots.Select(l => IndustrialParcels.TryFrame(l)!.Value)
            .OrderBy(l => Distance(l.Anchor, Terminal)).First();
        var anchor = lot.Anchor;
        var plot = scenario.Plots!.Single(p => p.Position == anchor);
        Send(new(ActionKind.AcceptProvincialSupport));
        Move(anchor);
        Send(new(ActionKind.BuyPlot, Plot: new(plot.Id)));
        Move(Terminal);
        Send(new(ActionKind.CollectProvincialSupply));
        var supply = View.OwnInventories.Single(i => i.Position == Terminal && i.Stock.Any(s => s.ItemId == "steel")).Id;
        var ground = new InventoryId(Engine.StorageOf(actor).Ground.Single(g => g.PlotId == plot.Id).InventoryId);
        PackSupply(supply, ground, anchor);
        Send(new(ActionKind.Build, BuildingTypeId: direction.IndustryId, Target: anchor));
        WaitUntil(() => View.OwnEnterprises.Length > 0);
        var enterprise = View.OwnEnterprises.Single();
        if (enterprise.RecipeId != Recipe.Id) Send(new(ActionKind.SetRecipe, Enterprise: enterprise.Id, RecipeId: Recipe.Id));
        foreach (var i in Recipe.Ingredients)
        {
            Transfer(ground, Carrier, i.ItemId, i.Quantity);
            Transfer(Carrier, enterprise.InputId, i.ItemId, i.Quantity);
        }
        Send(new(ActionKind.SetProductionEnabled, Enterprise: enterprise.Id, Enabled: true));
        WaitUntil(() => Stock(enterprise.OutputId, Recipe.OutputItem) >= Recipe.OutputQuantity);
        Transfer(enterprise.OutputId, Carrier, Recipe.OutputItem, Recipe.OutputQuantity);
        Move(Terminal);
        Sell(Recipe.OutputItem, true);
        startupFinished = Engine.Tick;
        while (true)
        {
            var ingredient = Recipe.Ingredients.Single();
            long capacity = scenario.Participants[0].InventoryCapacity;
            long batches = Math.Min(capacity / UnitVolume(ingredient.ItemId) / ingredient.Quantity,
                capacity / UnitVolume(Recipe.OutputItem) / Recipe.OutputQuantity);
            long input = batches * ingredient.Quantity;
            long output = batches * Recipe.OutputQuantity;
            Gather(ingredient.ItemId, input, anchor);
            Move(anchor);
            Transfer(Carrier, enterprise.InputId, ingredient.ItemId, input);
            WaitUntil(() => Stock(enterprise.OutputId, Recipe.OutputItem) >= output);
            Transfer(enterprise.OutputId, Carrier, Recipe.OutputItem, output);
            Move(Terminal);
            Sell(Recipe.OutputItem, false);
        }
    }

    private void SellRaw()
    {
        while (true)
        {
            var item = direction.InputItem;
            Gather(item, scenario.Participants[0].InventoryCapacity / UnitVolume(item), Terminal);
            Move(Terminal);
            Sell(item, false);
        }
    }

    private void Gather(string item, long amount, Cell destination)
    {
        while (amount > 0)
        {
            var view = View;
            var here = view.Participant.Position;
            var node = view.Resources.Where(n => n.ItemId == item && n.Stock > n.Reserved && (n.Owner is null || n.Owner == actor))
                .OrderBy(n => Distance(here, n.Position) + Distance(n.Position, destination)).FirstOrDefault()
                ?? throw new InvalidOperationException($"No available source of {item} at tick {Engine.Tick}");
            Move(node.Position);
            long quantity = Math.Min(amount, node.Stock - node.Reserved);
            if (Send(new(ActionKind.Harvest, Target: node.Position, ItemId: item, Quantity: quantity), false) != "Accepted") continue;
            Idle();
            amount -= quantity;
        }
    }

    private void Sell(string item, bool provincial)
    {
        while (Stock(Carrier, item) > 0)
        {
            var orders = View.CapitalOffers.Where(o => o.ItemId == item && o.RemainingQuantity > 0 && o.CreatedTick < Engine.Tick && o.ExpiresAtTick > Engine.Tick + 1)
                .OrderByDescending(o => o.UnitPriceMinor).ThenByDescending(o => o.RemainingQuantity).ToArray();
            if (orders.Length == 0)
            {
                if (provincial && Stock(Carrier, item) == Recipe.OutputQuantity &&
                    Send(new(ActionKind.SellProvincialOutput, ItemId: item, Quantity: Recipe.OutputQuantity), false) == "Accepted") return;
                // Wait for the next price/order publication.
                long next = Engine.Tick - Engine.Tick % scenario.CapitalDemand!.PeriodTicks + scenario.CapitalDemand.PeriodTicks + 1;
                WaitUntil(() => Engine.Tick >= next);
                continue;
            }
            var order = orders[0];
            long quantity = Math.Min(Stock(Carrier,item), order.RemainingQuantity);
            if (Send(new(ActionKind.SellAvailableToCapital, ItemId: item, Quantity: quantity, OfferId: order.Id), false) == "Accepted") Idle();
        }
    }

    private sealed class StudyLimitException : Exception;
}
