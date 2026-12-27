using System.Collections.Immutable;

namespace Simulation.Core;

public static class TradeRules
{
    public const string ConsumerProfile = "real-economy-v1-13";
    public const string LivingCityProfile = "real-economy-v1-12";
    public const string BalancedMarketProfile = "real-economy-v1-11";
    public const string DomesticMarketProfile = "real-economy-v1-10";
    public static bool Available(bool retail, ActionKind kind) => Available(retail,false,kind);
    public static bool Available(bool retail, bool live, ActionKind kind) => kind switch
    {
        ActionKind.SetProductCard or ActionKind.PackDelivery => live && retail,
        ActionKind.ProposeTrade or ActionKind.CounterTrade or ActionKind.AcceptTrade or ActionKind.RejectTrade
            or ActionKind.DeliverContract when live => retail,
        ActionKind.SetShelf or ActionKind.BuyGoods or ActionKind.PublishNeed or ActionKind.SetItinerary => retail,
        ActionKind.CreateSellOffer or ActionKind.ChangeSellOffer or ActionKind.SubmitBuyRequest or ActionKind.RaiseBid
            or ActionKind.WithdrawBid or ActionKind.CollectPurchase or ActionKind.CreateBuyOffer or ActionKind.AcceptDeliveryQuantity
            or ActionKind.WithdrawSupplyRequest or ActionKind.CancelBuyOffer or ActionKind.DeliverContract or ActionKind.ProposeTrade
            or ActionKind.CounterTrade or ActionKind.AcceptTrade or ActionKind.RejectTrade or ActionKind.SetLogisticsContract => !retail,
        _ => true
    };
    public static int Slots(int level, bool extra = false) => (level == 4 ? 5 : level) + (extra ? 1 : 0);
    public static int Pickup(int level) => 50 << (level - 1);
}

public sealed record PriceBand(long Minimum, long Maximum);
public sealed record Shelf(long Shop, string Item, long Price, bool Open, StockTarget? Target, PriceBand? Pricing);
public sealed record Listing(Shelf Shelf, long Seller, Cell Position, int Level, long Units, long CanOrder, long PaidVolume,
    long Sold, long Revenue, long Forecast);
public sealed record Receipt(long Id, long Buyer, long Shop, long Seller, long Inventory, Cell Position, string Item,
    long Quantity, long Remaining, long Price, long Tick);
public sealed record Need(long Buyer, string Item, long Quantity, long Ceiling, long Reserve, bool Automatic, long Funded = 0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] StockTarget? Policy=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] long FreightMinor=0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] long UntilTick=0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] long ReservedUnits=0);
public sealed record RetailView(ImmutableArray<Listing> Offers, ImmutableArray<Receipt> Waiting,
    ImmutableArray<Need> Demand, ImmutableArray<RouteRun> Routes,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<ConditionView> Service=default,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int TaxCarry=0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<CityOrder> Residents=default,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] ImmutableArray<ProductCard> Cards=default)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public CityDevelopment? Development { get; init; }
    public int Slots(int level) => TradeRules.Slots(level, Development?.ExtraShelf == true);
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<ConsumerSignal> ConsumerSignals { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<ConsumerOrder> ConsumerOrders { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PublicKit? Kit { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<WholesaleView> Wholesale {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SupplyRules? Supply {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Cell? MunicipalOffice {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<PublicOrder> InstitutionalOrders { get; init; }
}
internal sealed record Counter(long Shop, long Buyer, long Inventory);
internal sealed record RetailSave(Shelf[] Shelves, Receipt[] Waiting, Counter[] Counters, Need[] Demand, RouteRun[] Routes,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] ProductCard[]? Cards=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    WholesaleOrder[]? Wholesale=null);

public sealed partial class SimulationEngine
{
    public long ShopTurnoverMinor { get; private set; }
    public RouteRun? ActiveRoute(long vehicle) => _runs.GetValueOrDefault(vehicle);
    private readonly Dictionary<(long,string), Shelf> _shelves = [];
    private readonly Dictionary<long, Counter> _counters = [];
    private readonly SortedDictionary<long, Receipt> _waiting = [];
    private readonly Dictionary<(long,string), Need> _needs = [];
    private readonly Dictionary<(long,string), (long Units, long Money, long Since)> _sold = [];

    private void RecordSale(long shop, string item, long units, long money, long tick)
    {
        var key = (shop,item);
        var old = _sold.GetValueOrDefault(key, (0L,0L,tick));
        _sold[key] = (old.Item1 + units, old.Item2 + money, old.Item3);
    }

    private RetailSave? SaveRetail() => !EconomyRules.FreeTrade ? null :
        new([..SortedShelves()], [.._waiting.Values], [.._counters.Values.OrderBy(x => x.Inventory)],
            [..SortedNeeds()], [.._runs.Values.OrderBy(r => r.Id)], LiveMarket ? [..SortedCards()] : null, SupplyProfile==null?null:[.._wholesale.Values]);
    private IEnumerable<Shelf> SortedShelves() => _shelves.Values.OrderBy(x => x.Shop).ThenBy(x => x.Item,StringComparer.Ordinal);
    private IEnumerable<Need> SortedNeeds() => _needs.Values.OrderBy(x => x.Buyer).ThenBy(x => x.Item,StringComparer.Ordinal);

    private void RestoreRetail(RetailSave? saved)
    {
        if (EconomyRules.FreeTrade != (saved is not null)) throw new CheckpointException("InvalidTradeProfile");
        if (saved is null) return;
        if (LiveMarket != (saved.Cards!=null)) throw new CheckpointException("InvalidCommerceVersion");
        RestoreWholesale(saved.Wholesale);
        foreach (var card in saved.Cards??[])
        {
            ValidateCard(_buildings[card.Shop],card);
            _cards.Add((card.Shop,card.Item),card);
        }
        foreach (var s in saved.Shelves)
        {
            ValidateShelf(_buildings[s.Shop],s);
            _shelves.Add((s.Shop,s.Item),s);
        }
        foreach (var c in saved.Counters)
        {
            var inv = _economy.Inventories[c.Inventory];
            var shop = _buildings[c.Shop];
            if (shop.Type.Kind != BuildingKind.Shop && !(Living!=null && shop.Type.Kind==BuildingKind.Production) || inv.Owner != c.Buyer || inv.Position != shop.Position ||
                inv.Occupied(_items) > TradeRules.Pickup(shop.Level) / 2 || shop.Owner == c.Buyer ||
                _counters.Values.Any(other => other.Buyer == c.Buyer && other.Shop == c.Shop))
                throw new CheckpointException("InvalidCounter");
            _counters.Add(c.Inventory,c);
        }
        foreach (var r in saved.Waiting) _waiting.Add(r.Id,r);
        foreach (var n in saved.Demand) _needs.Add((n.Buyer,n.Item),n);
        foreach (var r in saved.Routes) _runs.Add(r.Vehicle,r);
        foreach (var e in _events.Where(e => e.Type == "ShelfSale"))
            RecordSale(e.EntityId,e.ItemId,e.Quantity,e.AmountMinor,e.Tick);
        ShopTurnoverMinor = _events.Where(e => e.Type == "ShopPurchase").Sum(e => e.AmountMinor);
        ValidateRetail();
    }

    private void ValidateRetail()
    {
        if (!EconomyRules.FreeTrade) return;
        foreach (var n in _needs.Values)
            if (!_actors.ContainsKey(n.Buyer) || !_items.ContainsKey(n.Item) || n.Quantity is <= 0 or > 1000000 ||
                n.Ceiling is <= 0 or > 1000000000 || n.Reserve < 0 ||
                (n.UntilTick==0 ? n.ReservedUnits!=0 : n.UntilTick<=Tick || n.UntilTick-Tick>MaxNeedAge ||
                    n.ReservedUnits<=0 || n.ReservedUnits>n.Quantity || n.Automatic || n.Policy!=null) ||
                !ValidPurchasingPolicy(n.Policy,n.Quantity,n.FreightMinor)) throw new CheckpointException("InvalidDemand");
        foreach (var b in _counters.Values.Select(x => x.Shop).Distinct())
            if (PickupSpace(_buildings[b],0,out _) < 0) throw new CheckpointException("InvalidCounter");
        foreach (var r in _waiting.Values)
            if (r.Remaining <= 0 || r.Remaining > r.Quantity || r.Price <= 0 ||
                !_counters.TryGetValue(r.Inventory,out var c) || c.Buyer != r.Buyer || c.Shop != r.Shop ||
                _buildings[c.Shop].Owner != r.Seller || _buildings[c.Shop].Position != r.Position ||
                _economy.Inventories[c.Inventory].Count(r.Item) == 0) throw new InvalidOperationException("Invalid receipt");
        foreach (var c in _counters.Values)
        {
            var inv = _economy.Inventories[c.Inventory];
            foreach (var p in inv.Stock)
                if (p.Value != _waiting.Values.Where(x => x.Inventory == c.Inventory && x.Item == p.Key).Sum(x => x.Remaining))
                    throw new InvalidOperationException("Pickup quantity mismatch");
        }
    }

    private long PickupSpace(BuildingState shop, long buyer, out long occupied)
    {
        long mine = 0;
        occupied = 0;
        foreach (var c in _counters.Values.Where(c => c.Shop == shop.Id))
        {
            long v = _economy.Inventories[c.Inventory].Occupied(_items);
            occupied += v;
            if (c.Buyer == buyer) mine += v;
        }
        int limit = TradeRules.Pickup(shop.Level);
        return Math.Min(limit - occupied, limit / 2 - mine);
    }

    private Listing ListingFor(Shelf shelf, long buyer)
    {
        var b = _buildings[shelf.Shop];
        var stock = _economy.Inventories[b.Input];
        long units = ProvincialSellable(b.Owner,shelf.Item,stock.Free(shelf.Item));
        long room = PickupSpace(b,buyer,out long paid);
        var sold = _sold.GetValueOrDefault((b.Id,shelf.Item));
        long forecast = b.Level < 4 ? 0 : (sold.Units * 120 / Math.Max(120, Tick + 1 - sold.Since));
        bool own = b.Owner == buyer;
        return new(own ? shelf : shelf with { Target = null, Pricing = null }, b.Owner,b.Position,b.Level,units,
            shelf.Open && !own ? stock.Fits(shelf.Item,units,_items[shelf.Item].UnitVolume,room) : 0,
            own ? paid : 0,own ? sold.Units : 0,own ? sold.Money : 0,own ? forecast : 0);
    }

    private Need[]? _barrierDemand;
    private IEnumerable<Need> DemandAtBarrier() => _controllerBatchView==null ? VisibleDemand() :
        _barrierDemand ??= VisibleDemand().ToArray();

    public RetailView? RetailOf(ParticipantId id)
    {
        if (!EconomyRules.FreeTrade || !_actors.ContainsKey(id.Value)) return null;
        return new([.. SortedShelves().Where(s => s.Open || _buildings[s.Shop].Owner == id.Value).Select(s => ListingFor(s,id.Value))],
            [.. _waiting.Values.Where(r => r.Buyer == id.Value)],
            [.. DemandAtBarrier().Select(n => n.Buyer == id.Value ? n : n with { Reserve = 0, ReservedUnits=0, Policy=null, FreightMinor=0 })],
            [.. _runs.Values.Where(r => r.Owner == id.Value).OrderBy(r => r.Id)],_town==null?default:[..Conditions(id)],SalesRemainder(id),_town==null?default:_town.Consumers!=null?AdvertisedNeeds():[..ResidentOrders(_town)],
            LiveMarket ? PublicCards() : default) { Development=Policy?.Development, Supply=SupplyProfile, MunicipalOffice=SupplyProfile!=null && Policy is {Contracts:not ContractAccess.Disabled}?TownHall:null, Wholesale=WholesaleFor(id.Value), Kit = KitView(), InstitutionalOrders = _town?.Facts?.Procurement?.Orders ?? default, ConsumerSignals = _consumerSignals, ConsumerOrders = _town?.Consumers?.Active ?? default };
    }

    private void ValidateShelf(BuildingState b, Shelf s)
    {
        if (b.Type.Kind != BuildingKind.Shop || DemolitionInventory(b.Input) || !_items.ContainsKey(s.Item))
            throw new RuleViolation("NotAvailable");
        if (!_shelves.ContainsKey((b.Id,s.Item)) && _shelves.Values.Count(v => v.Shop == b.Id) >= TradeRules.Slots(b.Level,Policy?.Development?.ExtraShelf == true))
            throw new RuleViolation("AssortmentFull");
        if (s.Price is <= 0 or > 1000000000 ||
            s.Target is { } t && (b.Level < 2 || !t.Valid || !Automated && t.Keep!=0 || t.Units > _economy.Inventories[b.Input].Capacity / _items[s.Item].UnitVolume) ||
            s.Pricing is { } p && (b.Level < 3 || p.Minimum <= 0 || p.Minimum > s.Price || p.Maximum < s.Price || p.Maximum > 1000000000))
            throw new RuleViolation("InvalidShelf");
    }

    private void SetShelf(ActorState actor, GameAction a)
    {
        var b = OwnBuilding(actor,a.Building);
        bool flexible = Policy?.Development?.FlexibleRotation == true;
        if (flexible && !a.Enabled && (b.Type.Kind!=BuildingKind.Shop || !_items.ContainsKey(a.ItemId)))
            throw new RuleViolation("NotAvailable");
        if (Automated && !a.Enabled)
        {
            var routes = _runs.Values.Where(r=>r.Plan.Stops.Any(s=>s.Actions.Any(op=>
                !op.Load && op.Inventory==b.Input && op.Item==a.ItemId))).OrderBy(r=>r.Id).ToArray();
            if (routes.Length > 0 && !flexible) throw new RuleViolation("RouteActive");
            // У отдельного задания на подвоз есть собственный флаг. Оставляем
            // запись для текущего рейса и его брони, отключаем следующий выезд.
            if (flexible)
            foreach (var line in _logistics.Values.Where(l=>l.Owner==actor.Id).OrderBy(l=>l.Id))
            for (int i=0;i<line.Queue.Count;i++)
            {
                var job=line.Queue[i];
                if (!job.Enabled || job.Delegated || job.Destination.Value!=b.Input || job.ItemId!=a.ItemId) continue;
                line.Queue[i]=job with {Enabled=false};
                Emit("TransportRouteSet",actor.Id,line.Id,a.ItemId,reason:"ShelfClosed");
            }
            foreach (var route in routes)
            {
                if (route.Finishing) continue;
                // Не отменяем уже погруженный товар и не перекладываем его на полку мгновенно.
                _runs[route.Vehicle] = route with {Finishing=true,Paused=false,Retry=0};
                Emit("RouteFinishing",actor.Id,route.Id);
            }
        }
        if (!a.Enabled && (flexible || a.UnitPriceMinor == 0)) _shelves.Remove((b.Id,a.ItemId));
        else
        {
            var shelf = new Shelf(b.Id,a.ItemId,a.UnitPriceMinor,a.Enabled,a.StockTarget,a.Pricing);
            ValidateShelf(b,shelf);
            _shelves[(b.Id,a.ItemId)] = shelf;
        }
        ConsumerShelfChanged = true;
        Emit("ShelfChanged",actor.Id,b.Id,a.ItemId,money:a.UnitPriceMinor,reason:a.Enabled ? "Open" : "Closed");
    }

    private void BuyGoods(ActorState buyer, GameAction a, string? command,Inventory? truck=null)
    {
        if (!_shelves.TryGetValue((a.Building.Value,a.ItemId), out var s) || !s.Open) throw new RuleViolation("NotAvailable");
        RequireUncommitted(buyer.Id,s.Item);
        var shop = _buildings[s.Shop];
        var seller = _actors[shop.Owner];
        if (seller == buyer || DemolitionInventory(shop.Input)) throw new RuleViolation("NotAvailable");
        if (a.UnitPriceMinor != s.Price) throw new RuleViolation("PriceChanged");
        if (a.Quantity <= 0 || a.Quantity > _economy.Inventories[shop.Input].Free(s.Item)) throw new RuleViolation("NoStock");
        RequireProvincialSale(seller.Id,s.Item,a.Quantity);
        bool direct = a.Enabled;
        if (direct)
        {
            if(truck==null)RequireIdle(buyer);
            if ((truck?.Position??buyer.Position) != shop.Position) throw new RuleViolation("NotAtLocation");
        }
        else if (_economy.Inventories[shop.Input].Shipment(s.Item,a.Quantity,_items[s.Item].UnitVolume) > PickupSpace(shop,buyer.Id,out _))
            throw new RuleViolation("PickupFull");
        long next = _nextId, id = next++, amount = checked(a.Quantity * s.Price);
        var counter = _counters.Values.FirstOrDefault(c => c.Shop == s.Shop && c.Buyer == buyer.Id);
        long dest = direct ? truck?.Id??buyer.Inventory : counter?.Inventory ?? next++;
        var tx = _economy.Begin(Tick);
        if (!direct && counter is null) tx.CreateInventory(dest,buyer.Id,shop.Position,TradeRules.Pickup(4));
        tx.MoveStock(shop.Input,dest,s.Item,a.Quantity);
        var order=_needs.GetValueOrDefault((buyer.Id,s.Item));
        bool funded=order is {UntilTick:>0};
        if (funded)
        {
            if (s.Price>order!.Ceiling || a.Quantity>CurrentNeed(order).Funded)
                throw new RuleViolation("OutsideFundedDemand");
            tx.ReleaseMoney(buyer.Account,NeedHold);
        }
        tx.Pay(buyer.Account,seller.Account,amount,"ShopPurchase");
        tx.Commit();
        _nextId = next;
        if (!direct)
        {
            if (counter is null) _counters.Add(dest,new(s.Shop,buyer.Id,dest));
            _waiting.Add(id,new(id,buyer.Id,s.Shop,seller.Id,dest,shop.Position,s.Item,a.Quantity,a.Quantity,s.Price,Tick));
        }
        // Одна оплаченная партия закрывает котировку, в том числе при частичной покупке.
        if (funded)
        {
            _needs.Remove((buyer.Id,s.Item));
            Emit("DemandPurchased",buyer.Id,id,s.Item,a.Quantity,amount);
        }
        ShopTurnoverMinor += amount;
        Emit("ShopPurchase",buyer.Id,id,s.Item,a.Quantity,amount,reason:s.Shop.ToString(),command:command);
        ShelfSale(s,a.Quantity,amount);
        Emit("ShopRevenue",seller.Id,id,s.Item,a.Quantity,amount,reason:s.Shop.ToString());
        if (direct) Emit("GoodsCollected",buyer.Id,id,s.Item,a.Quantity,reason:"0");
    }

    private void ShelfSale(Shelf s, long units, long amount)
    {
        RecordSale(s.Shop,s.Item,units,amount,Tick);
        Emit("ShelfSale",_buildings[s.Shop].Owner,s.Shop,s.Item,units,amount);
    }

    private void RecordCollection(long inventory, string item, long quantity)
    {
        if (!_counters.ContainsKey(inventory)) return;
        foreach (var r in _waiting.Values.Where(r => r.Inventory == inventory && r.Item == item).ToArray())
        {
            long units = Math.Min(quantity,r.Remaining);
            if (units == r.Remaining) _waiting.Remove(r.Id);
            else _waiting[r.Id] = r with { Remaining = r.Remaining - units };
            Emit("GoodsCollected",r.Buyer,r.Id,item,units,reason:(Tick-r.Tick).ToString());
            quantity -= units;
            if (quantity == 0) break;
        }
    }
}
