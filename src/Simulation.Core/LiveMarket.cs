using System.Collections.Immutable;

namespace Simulation.Core;

public enum OrderMode { Preorder, Paused, Closed }
public enum TradeReason
{
    None, Input, Materials, Maintenance, Busy, OwnUse, NoSupply, Deadline, Cost, SmallerLot,
    Price, Reserve, Covered, Withdrew, Disabled, NoRoom, Unreachable, NoAgreement
}
public sealed record CardTerms(long Price, long Limit, int LeadTicks, OrderMode Mode);
public sealed record ProductCard(long Seller,long Shop,Cell Position,string Item,CardTerms Terms);

// Каталог описывает намерение. Остаток, право немедленного заказа и цены полок остаются в Listing.
public static class CommerceV1
{
    public const int Recent = 16;
    public const int MaxActive = 4;
    public const int MaxRevisions = 3;
    public const int MaxLead = 1200;
    public static int Cards(int level) => TradeRules.Slots(level)+2;
}

public sealed partial class SimulationEngine
{
    private bool LiveMarket => EconomyRules.CommerceVersion==1 && SupplyProfile==null;
    private readonly Dictionary<(long,string),ProductCard> _cards=[];
    private ImmutableArray<ProductCard> _publicCards;
    private IEnumerable<ProductCard> SortedCards() => _cards.Values.OrderBy(x=>x.Shop).ThenBy(x=>x.Item,StringComparer.Ordinal);
    private ImmutableArray<ProductCard> PublicCards() => _publicCards.IsDefault ? _publicCards=[..SortedCards()] : _publicCards;

    private void ValidateCard(BuildingState shop,ProductCard card)
    {
        if (shop.Type.Kind!=BuildingKind.Shop || shop.Owner!=card.Seller || shop.Position!=card.Position ||
            DemolitionInventory(shop.Input) || !_items.ContainsKey(card.Item) ||
            card.Terms is not {Price:>0 and <=1000000000,Limit:>0 and <=1000000,LeadTicks:>0 and <=CommerceV1.MaxLead} ||
            !Enum.IsDefined(card.Terms.Mode)) throw new RuleViolation("InvalidCard");
        if (!_cards.ContainsKey((shop.Id,card.Item)) && _cards.Values.Count(x=>x.Shop==shop.Id)>=CommerceV1.Cards(shop.Level))
            throw new RuleViolation("CatalogFull");
    }

    private void SetProductCard(ActorState actor, GameAction a)
    {
        var b=OwnBuilding(actor,a.Building);
        if (a.Card is {} terms)
        {
            var card=new ProductCard(actor.Id,b.Id,b.Position,a.ItemId,terms);
            ValidateCard(b,card);
            _cards[(b.Id,a.ItemId)]=card;
        }
        else if (!_cards.Remove((b.Id,a.ItemId))) throw new RuleViolation("NotAvailable");
        _publicCards=default;
        Emit("ProductCardChanged",actor.Id,b.Id,a.ItemId,a.Card?.Limit??0,a.Card?.Price??0,a.Card?.Mode.ToString()??"Removed");
    }

    private ProductCard OpenCard(TradeTerms t) =>
        PublicCards().FirstOrDefault(c=>c.Seller==t.Seller.Value && c.Item==t.ItemId && c.Terms.Mode==OrderMode.Preorder)
            ?? throw new RuleViolation("NoPreorders");

    private void RequireUncommitted(long buyer,string item)
    {
        if (!LiveMarket) return;
        if (ActiveTalks(new(buyer)).Any(n=>n.Current.Terms.Buyer.Value==buyer && n.Current.Terms.ItemId==item) ||
            _deliveryContracts.Any(d=>d.ClosedTick==null && d.Buyer?.Value==buyer && d.ItemId==item))
            throw new RuleViolation("OrderPending");
    }

    private long CheckRequest(TradeTerms t)
    {
        long buyer=t.Buyer.Value;
        var card=OpenCard(t);
        RequireUncommitted(buyer,t.ItemId);
        RequireProductionItem(t.Destination.Value,t.ItemId);
        if (_waiting.Values.Any(r=>r.Buyer==buyer && r.Item==t.ItemId) ||
            _importPickups.TryGetValue(buyer,out var paid) && _economy.Inventories[paid.Value].Count(t.ItemId)>0 ||
            _enterprises.Values.Any(e=>e.Definition.OwnerId==buyer && e.SupplyPlans.Any(p=>p.ItemId==t.ItemId)) ||
            _needs.GetValueOrDefault((buyer,t.ItemId)) is {UntilTick:0})
            throw new RuleViolation("OrderPending");
        if (RecentTalks(t.Buyer).Any(n=>n.Current.Terms.Seller==t.Seller && n.Current.Terms.ItemId==t.ItemId &&
            n.Status!=NegotiationStatus.Accepted && Tick-n.ClosedTick<NegotiationRules.TtlTicks))
            throw new RuleViolation("TradeCooldown");
        return _shelves.GetValueOrDefault((card.Shop,t.ItemId)) is {Open:true} shelf ? ListingFor(shelf,buyer).Units : 0;
    }

    // Держим только физически полученную партию в рюкзаке поставщика. При разгрузке
    // одно резервирование атомарно заменяется резервом обычного объёмного переноса.
    private static string Parcel(long id) => $"parcel:{id}";
    private void PackDelivery(ActorState actor,GameAction a)
    {
        int i=_deliveryContracts.FindIndex(d=>d.Id==a.ContractId && d.Supplier.Value==actor.Id && d.ClosedTick==null);
        if (i<0) throw new RuleViolation("NotAvailable");
        var d=_deliveryContracts[i];
        if (d.NegotiationId==0 || d.Packed!=0 || a.Quantity<=0 || a.Quantity>d.UnprovidedQuantity)
            throw new RuleViolation("InvalidQuantity");
        RequireProvincialSale(actor.Id,d.ItemId,a.Quantity);
        var tx=_economy.Begin(Tick);
        tx.ReserveStock(actor.Inventory,Parcel(d.Id),d.ItemId,a.Quantity);
        tx.Commit();
        _deliveryContracts[i]=d with {PreparedQuantity=d.PreparedQuantity+a.Quantity,Packed=a.Quantity};
        Emit("DeliveryPacked",actor.Id,d.Id,d.ItemId,a.Quantity);
    }
}
