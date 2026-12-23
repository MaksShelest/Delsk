using Simulation.Core;

sealed partial class Study
{
    // Каждое действие проходит сессию. Изменения балансов проверяем после шага.
    ParticipantId actor = new(1);
    ParticipantObservation View => E.Observe(actor);
    EnterpriseView Plant => View.OwnEnterprises.Single();
    BuildingView Shop => View.OwnBuildings.Single(b => b.Kind == BuildingKind.Shop);
    InventoryId Bag => View.Participant.InventoryId;
    InventoryView Store(InventoryId id) => View.OwnInventories.Single(i => i.Id == id);
    long Units(InventoryId id, string item) => Store(id).Stock.Where(x => x.ItemId == item).Sum(x => x.Quantity - x.Reserved);
    long Volume(string item) => d.Items.Single(x => x.Id == item).UnitVolume;
    long Space(InventoryId id, string item)
    {
        var inv = Store(id);
        return (inv.Capacity - inv.OccupiedVolume - inv.ReservedCapacity) / Volume(item);
    }
    Cell Terminal => d.CapitalDemand!.Terminal;
    static int Distance(Cell a, Cell b) => Math.Abs(a.X - b.X) + Math.Abs(a.Z - b.Z);

    void Do(GameAction action)
    {
        long start = T;
        var id = session.Send(actor, action);
        Step();
        if (name == "G4" && action.Kind == ActionKind.MoveTo && E.Result(id)?.ReasonCode == "NoPath")
        {
            Until(T + 5);
            return;
        }
        if (E.Result(id) is not { Status: ResultStatus.Accepted })
            throw new InvalidOperationException($"{actor} {action.Kind} {action.ItemId} {action.Quantity} {E.Result(id)?.ReasonCode}");
        while (View.Participant.Busy)
        {
            if (T - start > 350) throw new TimeoutException(action.Kind.ToString());
            Step();
        }
        var k = $"{actor.Value}/{action.Kind}";
        used[k] = used.GetValueOrDefault(k) + T - start;
    }

    void Go(Cell dest)
    {
        long end = T + 300;
        while (View.Participant.Position != dest)
        {
            if (T >= end) throw new TimeoutException("Недоступен подход " + dest);
            Do(new(ActionKind.MoveTo, Target: dest));
        }
    }
    void Cart(int who)
    {
        actor = new(who);
        if (E.HandcartOf(actor) == null) Do(new(ActionKind.BuyHandcart));
        var cart = E.HandcartOf(actor)!;
        if (cart.Attached) return;
        Go(cart.Position);
        Do(new(ActionKind.AttachHandcart));
    }
    void Move(InventoryId from, InventoryId to, string item, long q)
    {
        long before = Units(from, item);
        if (q <= 0 || q > before || q > Space(to, item)) throw new InvalidDataException($"Груз {q} {item}, есть {before}, место {Space(to, item)}");
        Go(Store(from == Bag ? to : from).Position);
        Do(new(ActionKind.Transfer, Source: from, Destination: to, ItemId: item, Quantity: q));
        if (Units(from, item) != before - q) throw new InvalidDataException("Проверить выгрузку " + item);
    }
    void Carry(InventoryId from, InventoryId to, string item, long q)
    {
        while (q > 0)
        {
            long n = Math.Min(q, Space(Bag, item));
            Move(from, Bag, item, n);
            Move(Bag, to, item, n);
            q -= n;
        }
    }
    void Import(string item, long q, InventoryId? target = null)
    {
        var dest = target ?? Plant.InputId;
        // Выдача купленной партии остаётся в терминале до физического самовывоза.
        while (q > 0)
        {
            var supply = E.ProductionContentOf(actor)!.Imports.Single(x => x.ItemId == item);
            if (supply.Remaining == 0) { Until(Math.Max(T + 1, supply.NextRefreshTick)); continue; }
            long n = Math.Min(q, supply.Remaining);
            Do(new(ActionKind.BuyImport, ItemId: item, Quantity: n));
            Carry(E.ProductionContentOf(actor)!.Pickup!.Value, dest, item, n);
            q -= n;
        }
    }
    void Gather(string item, long q, InventoryId? target = null)
    {
        while (q > 0)
        {
            long n = Math.Min(q, Space(Bag, item));
            if (n == 0) throw new InvalidDataException("Нет места");
            var site = E.ResourceSites().Where(r => r.ItemId == item && r.Public && r.Stock - r.Reserved >= n)
                .MinBy(x => Distance(View.Participant.Position, x.Position))!;
            Go(site.Position);
            Do(new(ActionKind.Harvest, ItemId: item, Quantity: n));
            if (target != null) Move(Bag, target.Value, item, n);
            q -= n;
        }
    }
    void Produce(string id, int batches)
    {
        var recipe = d.Recipes.Single(r => r.Id == id);
        var p = Plant;
        foreach (var m in recipe.Ingredients)
            if (Units(p.InputId, m.ItemId) < m.Quantity * batches) throw new InvalidDataException($"Нет {m.ItemId} для {id}");
        if (p.RecipeId != id) Do(new(ActionKind.SetRecipe, Enterprise: p.Id, RecipeId: id));
        long start = T;
        Do(new(ActionKind.SetProductionEnabled, Enterprise: p.Id, Enabled: true));
        while (Plant.CompletedBatches < p.CompletedBatches + batches)
        {
            if (T - start > 200 + batches * recipe.FullStaffTicks * 5) throw new TimeoutException(id + " " + Plant.ReasonCode);
            Step();
        }
        Do(new(ActionKind.SetProductionEnabled, Enterprise: p.Id, Enabled: false));
        trace.Add(new { start, end = T, actor = actor.Value, id, batches, xp = E.DevelopmentOf(actor)!.Experience.Single(x => x.Industry == View.OwnBuildings.Single(b => b.Kind == BuildingKind.Production).TypeId).Total });
    }

    void List(string item, long price)
    {
        Do(new(ActionKind.SetShelf, Building: Shop.Id, ItemId: item, Enabled: true, UnitPriceMinor: price));
    }
    void Display(string item, long q, long price)
    {
        List(item, price);
        Carry(Plant.OutputId, Shop.InputId, item, q);
    }
    void Buy(int supplier, string item, long q, bool toPlant = true)
    {
        while (q > 0)
        {
            var sale = E.RetailOf(actor)!.Offers.Single(x => x.Seller == supplier && x.Shelf.Item == item);
            long n = Math.Min(q, Math.Min(sale.Units, Space(Bag, item)));
            if (n <= 0) throw new InvalidDataException($"Полка {supplier} {item}, осталось {sale.Units}");
            // Во время разгрузки машина может занимать подход к лавке.
            Go(sale.Position);
            Do(new(ActionKind.BuyGoods, Building: new(sale.Shelf.Shop), Enabled: true, ItemId: item, Quantity: n, UnitPriceMinor: sale.Shelf.Price));
            if (toPlant) Move(Bag, Plant.InputId, item, n);
            q -= n;
        }
    }

    void Export(InventoryId from, string item, long q, long deadline)
    {
        long remaining = q, start = T;
        while (remaining > 0 && T < deadline)
        {
            if (Units(Bag, item) == 0) Move(from, Bag, item, Math.Min(remaining, Space(Bag, item)));
            Go(Terminal);
            var order = View.CapitalOffers.Where(x => x.ItemId == item && x.RemainingQuantity > x.RequestedQuantity &&
                (x.ExpiresAtTick ?? long.MaxValue) > T && (x.CutoffTick ?? long.MaxValue) > T).MaxBy(x => x.UnitPriceMinor);
            if (order == null) { Step(); continue; }
            long before = Units(Bag, item);
            Do(new(ActionKind.SellAvailableToCapital, ItemId: item, OfferId: order.Id,
                Quantity: Math.Min(before, order.RemainingQuantity - order.RequestedQuantity)));
            while (Store(Bag).Stock.Any(s => s.Reserved > 0)) Step();
            remaining -= before - Units(Bag, item);
        }
        trace.Add(new { item, q, remaining, start, end = T });
    }
}
