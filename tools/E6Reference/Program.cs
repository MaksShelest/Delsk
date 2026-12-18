using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using System.Security.Cryptography;
using System.Text.Json;

var profile = EconomyCatalog.ForNewGame(EconomyProfile.Read(File.ReadAllText("config/vnext/economy.i4-mobile-equipment.json")),9);
if (profile.Id != RealEconomyV18.ProfileId) throw new InvalidDataException(profile.Id);
var map = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText("scenarios/vnext/compact-valley-i6c8c.json"),SimulationJson.Options)!;
var balance = VNextBalanceReader.Read(File.ReadAllBytes("config/vnext/balance.b1.json")).Balance!;
var game = OrdinaryNewGame.Resolve(map,profile,new(3,Seed:42,StartingIndustry:"woodworking"),vnextBalance:balance);
var controllers = JsonSerializer.Deserialize<AutonomousConfiguration>(File.ReadAllText("scenarios/baseline-controllers.json"),SimulationJson.Options)!;
var medium = controllers.ForOrdinary(game.Scenario,1,game.Controllers).Npcs[0] with { ActorId = 1, ProductionPolicy = null, PreferredInput = "wood" };
var settings = AlgorithmicController.WithEconomy(medium,profile.Npc);
if (settings.DecisionIntervalTicks != 5 || settings.CashReserveMinor != 6000 || !settings.CoherentEconomy)
    throw new InvalidDataException("Проверьте профиль NPC");

var experiments = new Dictionary<string, (string Industry, int Batches)> {
    ["R1w"] = ("woodworking",4), ["R1d"] = ("dairy",4), ["R1m"] = ("machinery",4),
    ["R3"] = ("woodworking",0), ["R4"] = ("woodworking",0), ["R5"] = ("woodworking",0),
    ["R6"] = ("woodworking",0), ["R7"] = ("woodworking",0), ["R7c"] = ("woodworking",0), ["R7u"] = ("woodworking",0), ["R7s"] = ("woodworking",0), ["R8"] = ("woodworking",0), ["R8a"] = ("woodworking",0),
    ["N1"] = ("woodworking",0), ["N2"] = ("woodworking",0)
};
foreach (var id in args) if (!experiments.ContainsKey(id)) throw new ArgumentException(id);
var hashes = new HashSet<string>();
var forks = new HashSet<string>();
foreach (var (id,(industry,batches)) in experiments)
{
    if (args.Length != 0 && !args.Contains(id)) continue;
    var d = game.Scenario;
    var lot = d.Layout!.IndustrialLots[3];
    var home = IndustrialParcels.TryFrame(lot)!.Value.Anchor;
    var definition = d with
    {
        Elections = d.Elections! with { PauseForBallots = false },
        Participants = [..d.Participants.Select(p => p.Id == 1 ? p with { CashMinor = 110000 } : p)],
        Plots = [..d.Plots!.Select(p => lot.Cells.Contains(p.Position) ? p with { OwnerId = 1 } : p)],
        Buildings = [..d.Buildings!.Select(b => b.OwnerId == 1 ? b with { Level = 2 } : b),
            new(8,1,home,industry,Enabled:batches == 0)]
    };
    if (id is "N1" or "N2") definition = d with { Elections = d.Elections! with { PauseForBallots = false } };
    var session = new GameSession(new(definition));
    try
    {
        var bench = new Bench(session,definition);
        if (id is "N1" or "N2")
        {
            var peers = controllers.ForOrdinary(game.Scenario,1,game.Controllers).Npcs
                .Select(p=>AlgorithmicController.WithEconomy(p,profile.Npc));
            forks.Add(bench.Natural(id,settings,peers));
        }
        else if (batches > 0) bench.Limit(id,batches);
        else
        {
            var hash = bench.Supply(id,settings);
            if (id is "R6" or "R7" or "R7c" or "R7u" or "R7s" or "R8" or "R8a") hashes.Add(hash);
        }
    }
    finally { Console.Error.WriteLine($"{id} ticks={session.Engine.Tick}"); }
}
if (hashes.Count > 1 || forks.Count > 1) throw new InvalidDataException("Разные стартовые состояния пары");

sealed partial class Bench(GameSession s, ScenarioDefinition d)
{
    static readonly ParticipantId Owner = new(1);
    SimulationEngine Engine => s.Engine;
    long Tick => Engine.Tick;
    long Cash => Engine.Observe(Owner).Account.BalanceMinor;
    EnterpriseView Line => Engine.Observe(Owner).OwnEnterprises.Single();
    InventoryId Bag => Engine.Observe(Owner).Participant.InventoryId;
    RecipeDefinition Recipe => d.Recipes.Single(r => r.Id == Line.RecipeId);
    static string Digest(object x) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(x,SimulationJson.Options)));
    static void Write(object x) => Console.WriteLine(JsonSerializer.Serialize(x,SimulationJson.Options));

    // Только штатные команды. Каждый переход и перемещение груза завершаются в Core.
    void Do(GameAction action)
    {
        var command = s.Send(Owner,action);
        s.Step();
        var result = Engine.Result(command)!;
        if (result.Status != ResultStatus.Accepted)
            throw new InvalidOperationException($"{Tick} {action.Kind} {action.ItemId} {result.ReasonCode}");
        long end = Tick + 240;
        while (Engine.Observe(Owner).Participant.Busy)
        {
            if (Tick >= end) throw new InvalidOperationException("Слишком долгое ожидание");
            s.Step();
        }
    }
    void Go(Cell to)
    {
        if (Engine.Observe(Owner).Participant.Position != to) Do(new(ActionKind.MoveTo,Target:to));
    }
    void Cart()
    {
        Do(new(ActionKind.BuyHandcart));
        Go(Engine.HandcartOf(Owner)!.Position);
        Do(new(ActionKind.AttachHandcart));
    }
    InventoryView Inventory(InventoryId id) => Engine.Observe(Owner).OwnInventories.Single(i => i.Id == id);
    long Units(InventoryId id,string item) => Inventory(id).Stock.Where(x => x.ItemId == item).Sum(x => x.Quantity-x.Reserved);
    void Import(string item,long q)
    {
        Do(new(ActionKind.BuyImport,ItemId:item,Quantity:q));
        var port = Engine.ProductionContentOf(Owner)!;
        var unit = d.Items.Single(i => i.Id == item).UnitVolume;
        while (q > 0)
        {
            long amount = Math.Min(Inventory(Bag).Capacity/unit,q);
            Go(port.Terminal);
            Do(new(ActionKind.Transfer,Source:port.Pickup!.Value,Destination:Bag,ItemId:item,Quantity:amount));
            Go(Inventory(Line.InputId).Position);
            Do(new(ActionKind.Transfer,Source:Bag,Destination:Line.InputId,ItemId:item,Quantity:amount));
            q -= amount;
        }
    }
    object CashBook(long after = 0)
    {
        var acct = Engine.Observe(Owner).Participant.AccountId;
        return Engine.Ledger().Where(x => x.Tick > after && (x.DebitAccount == acct || x.CreditAccount == acct))
            .GroupBy(x => x.Reason).ToDictionary(g => g.Key,g => g.Sum(x => x.CreditAccount == acct ? x.AmountMinor : -x.AmountMinor));
    }

    // R1 — серия конечных партий. R2 — реальная попытка продажи всей серии после выпуска.
    public void Limit(string id,int batches)
    {
        var recipe = Recipe;
        var initial = Engine.CapitalOf(Owner);
        Cart();
        foreach (var m in recipe.Ingredients) Import(m.ItemId,m.Quantity*batches);
        var stock = Inventory(Line.InputId).Stock;
        var start = Tick;
        var opening = Engine.ComputeStateHash();
        var cycles = new List<object>();
        long first = 0, workers = 0, postWorkers = 0, work = 0, active = 0, wages = 0;
        var startCash = Cash;
        var energy = Line.EnergyPaidMinor;
        var level = d.BuildingTypes!.Single(t=>t.Id==d.Buildings!.Single(b=>b.Id==8).TypeId).Levels[0];
        long rate = (level.WageMinor * 10000 + 75) / 150;
        s.Send(Owner,new(ActionKind.SetProductionEnabled,Enterprise:new(8),Enabled:true));
        while (Line.CompletedBatches < batches && Tick - start < 360)
        {
            var previous = Line;
            s.Step();
            var now = Line;
            if (now.ReasonCode != "Working") continue;
            if (first == 0) first = Tick;
            active++;
            workers += previous.Workshops.Single().Staff;
            postWorkers += now.Workshops.Single().Staff;
            var completed = now.CompletedBatches - previous.CompletedBatches;
            work += completed * recipe.FullStaffTicks * 100 + now.WorkDone - previous.WorkDone;
            if (completed == 0) continue;
            var payroll = Engine.Ledger().Where(l => l.Reason == "Wages").Sum(l => l.AmountMinor);
            var expected = (workers*rate) / 100;
            if (payroll != expected || work != now.CompletedBatches*recipe.FullStaffTicks*100 ||
                now.EnergyPaidMinor-energy != recipe.EnergyPerBatchMinor*now.CompletedBatches)
                throw new InvalidDataException($"{id} расчёт {expected} факт {payroll}");
            cycles.Add(new { first, last=Tick, wageMinor=payroll-wages, workersTotal=workers, postWorkersTotal=postWorkers, activeTotal=active,
                fullStaff=Tick-first+1==recipe.FullStaffTicks, output=Units(now.OutputId,recipe.OutputItem) });
            wages = payroll;
            first = 0;
        }
        if (Line.CompletedBatches != batches || Units(Line.OutputId,recipe.OutputItem)!=recipe.OutputQuantity*batches)
            throw new InvalidDataException(Line.ReasonCode);
        var finish = Tick;
        var spent = startCash-Cash;
        var finishHash = Engine.ComputeStateHash();
        var saleLimit = Tick + 150;
        var port = Engine.ProductionContentOf(Owner)!.Terminal;
        long remaining = batches * recipe.OutputQuantity;
        var unit = d.Items.Single(i => i.Id==recipe.OutputItem).UnitVolume;
        while (Tick < saleLimit && remaining > 0)
        {
            if (Units(Bag,recipe.OutputItem)==0)
            {
                Go(Inventory(Line.OutputId).Position);
                var amount = Math.Min(remaining,Inventory(Bag).Capacity/unit);
                Do(new(ActionKind.Transfer,Source:Line.OutputId,Destination:Bag,ItemId:recipe.OutputItem,Quantity:amount));
                Go(port);
            }
            var offer = Engine.Observe(Owner).CapitalOffers.Where(o => o.ItemId == recipe.OutputItem &&
                o.RemainingQuantity>0 && (o.ExpiresAtTick is null || o.ExpiresAtTick>Tick)).OrderByDescending(o=>o.UnitPriceMinor).FirstOrDefault();
            if (offer == null) { s.Step(); continue; }
            var amountBefore = Units(Bag,recipe.OutputItem);
            Do(new(ActionKind.SellAvailableToCapital,OfferId:offer.Id,Quantity:Math.Min(offer.RemainingQuantity,amountBefore),ItemId:recipe.OutputItem));
            while (Inventory(Bag).Stock.Any(x=>x.Reserved>0) && Tick < saleLimit+20) s.Step();
            remaining -= amountBefore-Units(Bag,recipe.OutputItem);
        }
        var events = Engine.EventsSince(0);
        var settlements = events.Where(x=>x.Type=="CapitalSaleSettled").Select(x=>new{x.Tick,x.ItemId,x.Quantity,x.AmountMinor}).ToArray();
        if (settlements.Sum(x=>x.Quantity)!=batches*recipe.OutputQuantity-remaining)
            throw new InvalidDataException("Продажи без расчёта");
        Engine.ValidateInvariants();
        Write(new { id, config = Digest(d), initial, recipe, stock, start, opening, finish, finishHash, cycles, work,
            spent, wages, energy=Line.EnergyPaidMinor-energy, settlements, remaining, ticks=Tick, cashBook=CashBook(),
            cash=Cash, capital=Engine.CapitalOf(Owner), tape=Digest(s.CommandTape), hash=Engine.ComputeStateHash() });
    }
}
