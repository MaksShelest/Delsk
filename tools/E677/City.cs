using Simulation.Hosting;
using Agents.Algorithmic;
using Simulation.Core;
using System.Collections.Immutable;
using System.Text.Json;

sealed partial class Study
{
    long baker, mill;
    void RunCity(string dir)
    {
        if (name is not ("City3" or "City5" or "City2" or "City0")) throw new ArgumentException(name);
        string source = Path.Combine(dir, "run");
        using var settings = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(source, "resolved-settings.json")));
        var controllers = new List<IController>();
        foreach (var row in settings.RootElement.GetProperty("controllers").EnumerateArray())
        {
            var state = row.GetProperty("state");
            long id = state.GetProperty("settings").GetProperty("actorId").GetInt64();
            if (state.GetProperty("memory").GetProperty("decisions").GetInt64() != 0 ||
                row.GetProperty("kind").GetString() != EntrepreneurController.OpportunityKind)
                throw new InvalidDataException("Требуется исходное состояние V9");
            var v9 = EntrepreneurController.Restore(new(EntrepreneurController.OpportunityKind, 1, new(id), state.GetRawText(), []));
            var assignment = d.StartingSpecializationRoster!.Single(x => x.ActorId == id);
            controllers.Add(assignment.IndustryId == "food" && name != "City0" ? new Switch(this, v9) : v9);
        }
        session.UseCompactControllerHistory();
        session.AttachControllers(controllers);
        Until(limit);
        // Журнал контроля читается только после траектории. План не видит будущих действий.
        var prefix = session.CommandTape.TakeWhile(c => c.SubmittedAtTick < fork).ToArray();
        var reference = File.ReadLines(Path.Combine(source, "commands.jsonl"))
            .Select(line => JsonSerializer.Deserialize<RecordedCommand>(line, SimulationJson.Options)!)
            .TakeWhile(c => c.SubmittedAtTick < fork).ToArray();
        if (Hash(prefix) != Hash(reference) || (name != "City0" && baker == 0))
            throw new InvalidDataException("Не совпал префикс или не было переключения");
        trace.Add(new { fork, prefix = prefix.Length, hash = Hash(prefix), baker, mill });
    }
    long fork = long.MaxValue;

    // Один момент ветвления. Для анализа записываем решение копии V9 на том же
    // наблюдении с той же памятью. Копия не посылает команд и не влияет на мир.
    sealed class Switch(Study plan, EntrepreneurController v9) : IController
    {
        bool active;
        long review;
        public ParticipantId Actor => v9.Actor;
        public bool UsesEconomicPlanning => true;
        public bool UsesSaleFeedback => true;
        public ControllerCheckpoint Capture() => !active ? v9.Capture() :
            new("reference-e677", 1, Actor, Json(new { plan.name, plan.baker, plan.mill, review }), []);
        public void CommandSubmitted(string id) { if (!active) v9.CommandSubmitted(id); }
        public ControllerDecision Decide(ControllerObservation o, ImmutableArray<CommandResult> feedback)
        {
            if (!active)
            {
                if ((plan.baker != 0 && plan.name == "City2") || o.Participant.Busy ||
                    o.Economics?.Handcart?.Attached != true ||
                    o.Enterprises is not [{ Level: 1, RecipeId: "mill_flour", CompletedBatches: > 0 } line] ||
                    o.Inventories.Single(x => x.Id == o.Participant.InventoryId).OccupiedVolume > 0 ||
                    o.OwnDeliveryContracts.Any(c => c.ClosedTick == null) ||
                    o.Retail!.Offers.Any(x => x.Seller == Actor.Value && x.Units > 0) ||
                    o.Inventories.Single(x => x.Id == line.OutputId).OccupiedVolume == 0)
                    return v9.Decide(o, feedback);
                var other = EntrepreneurController.Restore(v9.Capture());
                var shadow = other.Decide(o, feedback);
                if (shadow.Actions.Length == 0) return v9.Decide(o, feedback);
                if (plan.baker == 0) plan.baker = Actor.Value;
                else plan.mill = Actor.Value;
                active = true;
                plan.fork = Math.Min(o.Tick, plan.fork);
                plan.trace.Add(new
                {
                    o.Tick,
                    actor = Actor.Value,
                    o.Participant.Position,
                    o.Account.AvailableMinor,
                    line,
                    o.Inventories,
                    signal = o.Retail.ConsumerSignals.SingleOrDefault(x => x.Sales.Item == "bread"),
                    offers = o.CapitalOffers.Where(x => x.ItemId is "flour" or "bread" && x.RemainingQuantity > 0),
                    shadow,
                    memory = Hash(v9.Capture()),
                    hash = plan.E.ComputeStateHash()
                });
            }
            if (o.Participant.Busy || o.Tick < review) return new("Wait", "BusyOrReview", [], false);
            review = o.Tick + 5;
            var action = plan.Next(o, Actor.Value == plan.baker);
            return action == null ? new("Wait", "NoTask", [], false) : new("Reference", action.Kind.ToString(), [action]);
        }
    }

    // Узкое расписание. Сначала обязательный груз, затем реализация и пополнение.
    // City2 фиксирует местный канал, City3 назначает второго мельника, City5
    // сравнивает немедленную ликвидность с прогнозом оплаты следующих партий.
    GameAction? Next(ControllerObservation o, bool bake)
    {
        var p = o.Participant;
        var line = o.Enterprises.Single();
        var shop = o.Buildings.Single(x => x.Kind == BuildingKind.Shop);
        ControllerInventory Inv(InventoryId id) => o.Inventories.Single(i => i.Id == id);
        var bag = Inv(p.InventoryId);
        var input = Inv(line.InputId);
        var output = Inv(line.OutputId);
        var shelf = Inv(shop.InputId);
        var retail = o.Retail!;
        var port = o.ProductionContent!;
        long Free(ControllerInventory i, string item) => i.Stock.Where(x => x.ItemId == item).Sum(x => x.Quantity - x.Reserved);
        long Room(ControllerInventory i, string item) => (i.Capacity - i.OccupiedVolume - i.ReservedCapacity) / Volume(item);
        GameAction At(Cell dest, GameAction a) => p.Position == dest ? a : new(ActionKind.MoveTo, Target: dest);
        GameAction Transfer(ControllerInventory from, ControllerInventory to, string item, long q) =>
            At(from == bag ? to.Position : from.Position, new(ActionKind.Transfer, Source: from.Id, Destination: to.Id, ItemId: item, Quantity: q));
        CapitalOfferView? Bid(string item) => o.CapitalOffers.Where(x => x.ItemId == item && x.RemainingQuantity > x.RequestedQuantity &&
            (x.ExpiresAtTick ?? long.MaxValue) > o.Tick && (x.CutoffTick ?? long.MaxValue) > o.Tick).MaxBy(x => x.UnitPriceMinor);
        GameAction? Sell(string item, long q) => Bid(item) is not { } bid ? null : At(bid.Position,
            new(ActionKind.SellAvailableToCapital, ItemId: item, Quantity: Math.Min(q, bid.RemainingQuantity - bid.RequestedQuantity), OfferId: bid.Id));
        if (bag.Stock.Any(s => s.Reserved > 0)) return null;
        string good = bake ? "bread" : "flour";
        var old = retail.Offers.FirstOrDefault(x => x.Seller == p.Id.Value && x.Shelf.Item != good);
        if (old != null) return new(ActionKind.SetShelf, Building: shop.Id, ItemId: old.Shelf.Item);
        var signal = retail.ConsumerSignals.SingleOrDefault(x => x.Sales.Item == "bread");
        long price = bake ? Math.Min(61, signal?.MeanImportMinor ?? 61) : 158;
        if (!retail.Offers.Any(x => x.Seller == p.Id.Value && x.Shelf.Item == good && x.Shelf.Open))
            return new(ActionKind.SetShelf, Building: shop.Id, ItemId: good, Enabled: true, UnitPriceMinor: price);
        long flour = Free(bag, "flour"), bread = Free(bag, "bread"), grain = Free(bag, "grain");
        if (grain > 0) return Transfer(bag, input, "grain", grain);
        if (bake && flour > 0) return Transfer(bag, input, "flour", flour);
        long load = bake ? bread : flour;
        if (load > 0)
        {
            long room = Room(shelf, good);
            long target = bake ? 50 : 14;
            long q = Math.Min(load, Math.Min(room, target - Free(shelf, good)));
            if (q > 0) return Transfer(bag, shelf, good, q);
            return Sell(good, load);
        }
        string recipe = bake ? "bake_bread" : "mill_flour";
        if (line.RecipeId != recipe)
        {
            if (line.BatchId != 0) return null;
            return line.Enabled ? new(ActionKind.SetProductionEnabled, Enterprise: line.Id, Enabled: false)
                : new(ActionKind.SetRecipe, Enterprise: line.Id, RecipeId: recipe);
        }
        if (!line.Enabled) return new(ActionKind.SetProductionEnabled, Enterprise: line.Id, Enabled: true);
        long ready = Free(output, good);
        long needed = bake ? 2 : 14;
        string material = bake ? "flour" : "grain";
        long stock = Free(input, material);
        if (ready > 0 && (ready >= Room(bag, good) - 2 || stock < needed || limit - T < 120))
        {
            long local = Math.Min(Room(shelf, good), Math.Max(0, (bake ? 50 : 14) - Free(shelf, good)));
            long q = Math.Min(ready, Room(bag, good));
            if (local >= q || !bake || name != "City2" && Bid(good) != null && local == 0)
                return Transfer(output, bag, good, q);
        }
        if (stock >= needed * 2 || ready > 100 || T + 60 >= limit) return null;
        if (bake && name != "City5" && Free(output, "flour") >= 2)
            return Transfer(output, bag, "flour", Math.Min(14, Free(output, "flour")));
        if (port.Pickup is { } pickup && Inv(pickup) is { } paid && Free(paid, material) > 0)
            return Transfer(paid, bag, material, Math.Min(Room(bag, material), Free(paid, material)));
        if (bake && name == "City5")
        {
            var offer = retail.Offers.FirstOrDefault(x => x.Seller == mill && x.Shelf.Item == "flour" && x.Units >= 2);
            var order = ScheduleBread(o, input, shelf, output, bag, offer, price);
            return order.Source switch
            {
                "store" => Transfer(output, bag, "flour", order.Input),
                "partner" => At(offer!.Position, new(ActionKind.BuyGoods, Building: new(offer.Shelf.Shop), Enabled: true,
                    ItemId: "flour", Quantity: order.Input, UnitPriceMinor: offer.Shelf.Price)),
                "terminal" => new(ActionKind.BuyImport, ItemId: "flour", Quantity: order.Input),
                _ => null
            };
        }
        if (bake && name == "City3" && retail.Offers.FirstOrDefault(x => x.Seller == mill && x.Shelf.Item == "flour" &&
            x.Units >= 2 && x.Shelf.Price <= 165) is { } supplier)
            return At(supplier.Position, new(ActionKind.BuyGoods, Building: new(supplier.Shelf.Shop), Enabled: true,
                ItemId: "flour", Quantity: Math.Min(14, supplier.Units), UnitPriceMinor: supplier.Shelf.Price));
        if (!bake)
        {
            var site = o.Resources.Where(r => r.ItemId == "grain" && r.Stock - r.Reserved >= 25 &&
                ResourceRightsRules.Manual(ResourceRightsRules.Applies(o.Economics?.ResourceRights), r.Public, r.Owner?.Value,
                    r.Tenant?.Value, r.LeaseUntil, p.Id.Value, T)).MinBy(r => Distance(r.Position, p.Position) + Distance(r.Position, input.Position));
            if (site != null) return At(site.Position, new(ActionKind.Harvest, ItemId: "grain", Quantity: 25));
        }
        long units = Math.Min(14, port.Imports.Single(x => x.ItemId == material).Remaining);
        return units < needed || o.Account.AvailableMinor < 9500 ? null : new(ActionKind.BuyImport, ItemId: material, Quantity: units);
    }
}
