using Simulation.Core;

namespace Simulation.Hosting;

/// <summary>Черновик игрока. Не резервирует деньги или товар и не планирует команды.</summary>
public sealed record EnterpriseTradePlan(
    string Item, long PerBatch, long Available, long Ordered, long InTransit, long DefaultPriceMinor,
    InventoryView Stock, BuildingView? Shop, MarketOfferView? Lot, CapitalOfferView? Capital)
{
    public long Shortage(int batches) =>
        (long)Int128.Clamp((Int128)batches*PerBatch-Available-InTransit-Ordered,0,long.MaxValue);

    public static EnterpriseTradePlan Read(ScenarioDefinition scenario, PlayerView view, EnterpriseView enterprise,
        RecipeDefinition recipe, string item, bool sale)
    {
        var me = view.Participant.Id;
        var stock = view.Inventories.Single(i => i.Id == (sale ? enterprise.OutputId : enterprise.InputId));
        long available = stock.Stock.Where(s => s.ItemId == item).Sum(s => s.Quantity-s.Reserved);
        long ordered = (view.BuyOffers ?? []).Where(o => o.Buyer == me && o.ItemId == item &&
            o.DestinationInventory == stock.Id && o.Status == "Open").Sum(o => o.RemainingQuantity);
        long transit = (view.Contracts ?? []).Where(c => c.Buyer == me && c.ItemId == item &&
            c.DestinationInventory == stock.Id && c.ClosedTick is null).Sum(c => c.RemainingQuantity);
        var shop = view.Buildings.FirstOrDefault(b=>b.OwnerId==me && b.Kind==BuildingKind.Shop);
        var lot = view.Market?.Offers.Where(o=>o.ItemId==item && o.Seller!=me &&
            o.Status==MarketOfferStatus.Collecting && o.CutoffTick>view.Tick &&
            view.TradingParticipants.Contains(o.Seller) && !o.Bids.Any(b=>b.Buyer==me))
            .OrderBy(o=>o.BasePriceMinor).ThenBy(o=>o.Id).FirstOrDefault();
        var capital = view.CapitalOffers.Where(o=>o.ItemId==item && o.RemainingQuantity>0 &&
            (o.ExpiresAtTick is null || o.ExpiresAtTick>view.Tick) && (o.CutoffTick is null || o.CutoffTick>view.Tick))
            .OrderByDescending(o=>o.UnitPriceMinor).ThenBy(o=>o.Id).FirstOrDefault();
        long price = (sale ? capital?.UnitPriceMinor : lot?.BasePriceMinor) ?? scenario.Items.Single(i=>i.Id==item).BasePriceMinor;
        return new(item, sale ? recipe.OutputQuantity : recipe.Ingredients.Single(i=>i.ItemId==item).Quantity,
            available,ordered,transit,Math.Max(1,price),stock,shop,lot,capital);
    }

    public GameAction? Publish(bool sale, long quantity, long unitPrice) =>
        sale ? Shop is null ? null : PlayerDesk.PublishLot(Shop.Id.Value,Item,quantity,unitPrice,Stock.Id.Value)
            : new(ActionKind.CreateBuyOffer,ItemId:Item,Destination:Stock.Id,Quantity:quantity,UnitPriceMinor:unitPrice);
}
