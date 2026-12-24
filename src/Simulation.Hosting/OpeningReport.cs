using Simulation.Core;

namespace Simulation.Hosting;

// Полный срез исследователя. В клиент отправляется только обезличенная история публичного рынка.
internal static class OpeningReport
{
    internal static object Create(SimulationEngine engine, ScenarioDefinition scenario, WorldView world)
    {
        var roster = scenario.StartingSpecializationRoster!;
        var rules = scenario.Economy!.StartingSpecializations!.Opening;
        var events = engine.EventsSince(0);
        var channels = events.Where(e => e.Type is "ShopPurchase" or "ShelfChanged" or "GoodsCollected" or "MarketOfferPublished" or "BuyOfferPublished" or
            "PurchaseCollected" or "DeliveryReceived" or "StockTransferred" or "ProvincialSupplyDelivered" or
            "ImportPurchased" or "DurablePurchase" or "ResidentPurchase" or "MunicipalFood" or "CapitalSaleSettled" or "ProvincialOutputPurchased").ToArray();
        long? First(Func<SimulationEvent, bool> predicate) => channels.FirstOrDefault(predicate)?.Tick;
        var local = world.DeliveryContracts.Where(d => d.Buyer.HasValue).ToDictionary(d => d.Id);
        var orders = world.BuyOffers.ToDictionary(b => b.Id);
        var collected = channels.Where(e => e.Type == "GoodsCollected").GroupBy(e => e.EntityId)
            .ToDictionary(g => g.Key,g => g.Sum(e => e.Quantity));
        var stalls = world.Buildings.Where(b => b.Kind == BuildingKind.Shop).ToDictionary(b => b.Id.Value);
        var trades = world.MarketAllocations.Select(a => (a.Id, a.Seller, a.Buyer, a.CollectedQuantity, a.PaidMinor, a.Status))
            .Concat(local.Values.Select(d => (d.Id, d.Supplier, d.Buyer!.Value, d.DeliveredQuantity, d.PaidMinor, d.Status)))
            .Concat(channels.Where(e => e.Type == "ShopPurchase").Select(e =>
                (e.EntityId,stalls[long.Parse(e.ReasonCode)].OwnerId,e.ActorId!.Value,e.Quantity,e.AmountMinor,
                 collected.GetValueOrDefault(e.EntityId) == e.Quantity ? "Fulfilled" : "Waiting")))
            .Where(t => t.Item5 > 0).ToArray();
        var people = roster.Select(a =>
        {
            var package = StartingSpecializations.Package(scenario, a.ActorId, a.IndustryId);
            var program = engine.ProvincialProgramOf(new(a.ActorId));
            var shop = world.Buildings.FirstOrDefault(b => b.Kind == BuildingKind.Shop && b.OwnerId.Value == a.ActorId);
            var initial = scenario.Buildings?.SingleOrDefault(b => b.OwnerId == a.ActorId &&
                scenario.BuildingTypes!.Any(t => t.Id == b.TypeId && t.Kind == BuildingKind.Shop));
            var stock = world.Inventories.FirstOrDefault(i => i.Id == shop?.InputId);
            var grant = channels.Where(e => e.Type == "ProvincialSupplyDelivered" && e.ActorId?.Value == a.ActorId).ToArray();
            long supplied = grant.Where(e => e.ItemId == package.Item).Sum(e => e.Quantity);
            long extra = Math.Clamp(supplied - package.BaseUnits - package.Construction.Where(m => m.ItemId == package.Item)
                .Sum(m => m.Quantity), 0, package.ExtraUnits);
            long unsoldVolume = stock?.Stock.Sum(s => checked((s.Quantity - world.MarketAllocations
                .Where(m => m.SourceInventory == stock.Id && m.ItemId == s.ItemId).Sum(m => m.RemainingQuantity))
                * scenario.Items.Single(i => i.Id == s.ItemId).UnitVolume)) ?? 0;
            return new
            {
                a.ActorId, a.IndustryId, a.Decision, package.Competitors, package.Percent, package.Item, package.BaseUnits,
                package.ExtraUnits, receivedExtra = extra, grantGoodsMinor = grant.Sum(e => e.AmountMinor),
                grantCashMinor = program is null ? 0 : program.ConstructionReserved - program.ConstructionRemaining +
                    program.ParcelReserved - program.ParcelRemaining + program.OperatingReserved - program.OperatingRemaining,
                stall = initial?.Id, unsoldVolume,
                firstUse = First(e => e.Type == "StockTransferred" && e.EntityId == shop?.InputId.Value ||
                    e.Type == "MarketOfferPublished" && e.ActorId?.Value == a.ActorId ||
                    e.Type == "DeliveryReceived" && local.TryGetValue(e.EntityId, out var d) && d.DestinationInventory == shop?.InputId && shop != null ||
                    e.Type == "BuyOfferPublished" && orders.TryGetValue(e.EntityId, out var o) && o.DestinationInventory == shop?.InputId)
            };
        }).ToArray();
        object Channel(Func<SimulationEvent,bool> match)
        {
            var sales = channels.Where(e => e.AmountMinor > 0 && match(e)).ToArray();
            return new { units = sales.Sum(e => e.Quantity), minor = sales.Sum(e => e.AmountMinor) };
        }
        return new
        {
            world.Tick, mode = rules?.Mode ?? "legacy", rules?.MaximumPercent,
            unique = roster.Select(a => a.IndustryId).Distinct().Count(), people,
            firstOffer = First(e => e.Type is "ShelfChanged" or "MarketOfferPublished" or "BuyOfferPublished"),
            firstPurchase = First(e => e.Type is "ShopPurchase" or "PurchaseCollected" || e.Type == "DeliveryReceived" && local.ContainsKey(e.EntityId)),
            local = new { completed = trades.Count(t => t.Item6 == "Fulfilled"), paid = trades.Length,
                units = trades.Sum(t => t.Item4), minor = trades.Sum(t => t.Item5),
                pairs = trades.Select(t => (Math.Min(t.Item2.Value,t.Item3.Value), Math.Max(t.Item2.Value,t.Item3.Value))).Distinct().Count() },
            unsoldVolume = people.Sum(p => p.unsoldVolume),
            prices = engine.LocalPrices().Where(p => p.Lifetime.Units > 0).Select(p => new { p.ItemId, p.Recent, p.Lifetime }),
            residents = Channel(e => e.Type is "ResidentPurchase" or "DurablePurchase"), municipal = Channel(e => e.Type == "MunicipalFood"),
            exports = Channel(e => e.Type == "CapitalSaleSettled" || e.Type == "DeliveryReceived" && !local.ContainsKey(e.EntityId)),
            province = Channel(e => e.Type == "ProvincialOutputPurchased"), imports = Channel(e => e.Type == "ImportPurchased")
        };
    }
}
