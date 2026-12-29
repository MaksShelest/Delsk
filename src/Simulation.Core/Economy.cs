namespace Simulation.Core;

internal sealed class MoneyAccount(long id, string kind, long balance)
{
    public long Id { get; } = id;
    public string Kind { get; } = kind;
    public long Balance { get; set; } = balance;
    internal int TaxCarry { get; set; }
    public Dictionary<string, long> Holds { get; } = new(StringComparer.Ordinal);
    public long Reserved => Holds.Values.Aggregate(0L, (s, n) => checked(s + n));
    public long Available => checked(Balance - Reserved);
    public MoneyAccount Copy()
    {
        var copy = new MoneyAccount(Id, Kind, Balance){TaxCarry=TaxCarry};
        foreach (var pair in Holds) copy.Holds.Add(pair.Key, pair.Value);
        return copy;
    }
}
internal record StockReservation(string Item, long Quantity);
internal sealed partial class Inventory(long id, long owner, Cell position, long capacity)
{
    public long Id { get; } = id;
    public long Owner { get; } = owner;
    public Cell Position { get; set; } = position;
    public long Capacity { get; set; } = capacity;
    public Dictionary<string, long> Stock { get; } = new(StringComparer.Ordinal);
    public Dictionary<long,OverflowLot> Overflow {get;}=[];
    public Dictionary<string, StockReservation> Reservations { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, long> CapacityHolds { get; } = new(StringComparer.Ordinal);
    public long Count(string item) => Stock.GetValueOrDefault(item);
    public long Reserved(string item) => Reservations.Values.Where(x => x.Item == item)
        .Aggregate(0L, (s, x) => checked(s + x.Quantity));
    public long Free(string item) => checked(Count(item) - Reserved(item));
    public long Occupied(IReadOnlyDictionary<string, ItemDefinition> items) => Stock.Aggregate(0L,
        (s, x) => checked(s + checked(x.Value * items[x.Key].UnitVolume))) - SavedFifths(items)/5;
    public long Incoming => CapacityHolds.Values.Aggregate(0L, (s, x) => checked(s + x));
    public Inventory Copy()
    {
        var copy = new Inventory(Id, Owner, Position, Capacity) {Boxes=Boxes==null?null:[..Boxes]};
        foreach(var p in Overflow)copy.Overflow.Add(p.Key,p.Value);
        foreach (var pair in Stock) copy.Stock.Add(pair.Key, pair.Value);
        foreach (var pair in Reservations) copy.Reservations.Add(pair.Key, pair.Value);
        foreach (var pair in CapacityHolds) copy.CapacityHolds.Add(pair.Key, pair.Value);
        return copy;
    }
}
internal record LedgerEntry(long Tick, long DebitAccount, long CreditAccount, long AmountMinor, string Reason);

/// <summary>Single writer. Transactions stage changed accounts/inventories before replacing them.</summary>
internal sealed class EconomyStore(IReadOnlyDictionary<string, ItemDefinition> items)
{
    internal IndustrialRules? Industry {get;set;}
    internal long Treasury {get;set;}
    internal long WageTax {get;private set;}
    internal long CollectedTax {get;private set;}
    public Dictionary<long, MoneyAccount> Accounts { get; } = [];
    public Dictionary<long, Inventory> Inventories { get; } = [];
    private readonly List<LedgerEntry> _ledger = [];
    public IReadOnlyList<LedgerEntry> Ledger => _ledger;
    // Производная пагинация по личному счёту. Порядок и локальный номер те же, что в Ledger.
    internal sealed class Statement
    {
        public readonly List<LedgerEntry> Rows = [];
        public Int128 Incoming, Outgoing, GoodsSales;
    }
    private readonly Dictionary<long,Statement> _statements = [];
    private readonly Dictionary<string,List<LedgerEntry>> _byReason = new(StringComparer.Ordinal);
    internal IReadOnlyList<LedgerEntry> Entries(string reason) =>
        _byReason.TryGetValue(reason,out var entries) ? entries : [];

    // Договоры с казной и с частным покупателем используют один вид эскроу.
    // Сохраняем источник его единственного пополнения как производный индекс.
    private readonly Dictionary<long,long> _funders = [];
    internal bool IsBusinessSale(long from,long to,string reason)
    {
        if (reason is "DeliveryPayment" or "PickupPayment") from = _funders.GetValueOrDefault(from);
        else if (reason is not ("ShopPurchase" or "WholesalePayment")) return false;
        return from != to && Accounts.GetValueOrDefault(from)?.Kind == "Participant" &&
            Accounts.GetValueOrDefault(to)?.Kind == "Participant";
    }

    private void AppendLedger(IEnumerable<LedgerEntry> rows)
    {
        foreach (var row in rows)
        {
            _ledger.Add(row);
            if (row.Reason is "DeliveryFunding" or "MarketEscrow") _funders[row.CreditAccount] = row.DebitAccount;
            if(row.Reason is "SalesTax" or "EnterpriseIncomeTax")CollectedTax=checked(CollectedTax+row.AmountMinor);
            else if(row.Reason?.StartsWith("ResidentIncomeTax:",StringComparison.Ordinal)==true)
            {
                WageTax=checked(WageTax+row.AmountMinor);
                CollectedTax=checked(CollectedTax+row.AmountMinor);
            }
            if (row.Reason is null) continue;
            if (!_byReason.TryGetValue(row.Reason,out var group)) _byReason.Add(row.Reason,group = []);
            group.Add(row);
        }
    }
    private int _indexed;
    internal Statement StatementOf(long id)
    {
        Statement Get(long account)
        {
            if (!_statements.TryGetValue(account,out var history)) _statements.Add(account,history = new());
            return history;
        }
        while (_indexed < _ledger.Count)
        {
            var entry = _ledger[_indexed++];
            var debit = Get(entry.DebitAccount);
            var credit = Get(entry.CreditAccount);
            debit.Rows.Add(entry);
            if (credit != debit) credit.Rows.Add(entry);
            debit.Outgoing = checked(debit.Outgoing + entry.AmountMinor);
            credit.Incoming = checked(credit.Incoming + entry.AmountMinor);
            if (entry.Reason is "ShopPurchase" or "WholesalePayment" or "CapitalSettlement" or "PickupPayment" or "DeliveryPayment" or "ProvincialOutputPurchase" or "KitPayment" or "InstitutionPurchase" or "DurablePurchase" or "ResidentPurchase" or "MunicipalFood")
                credit.GoodsSales = checked(credit.GoodsSales + entry.AmountMinor);
        }
        return Get(id);
    }
    internal void RestoreLedger(IEnumerable<LedgerEntry> rows) { WageTax=0; CollectedTax=0; _ledger.Clear(); _funders.Clear(); _statements.Clear(); _indexed = 0; _byReason.Clear(); AppendLedger(rows); }
    public long InitialMoney { get; set; }
    public long ExternalIn { get; private set; }
    public long ExternalOut { get; private set; }
    internal void RestoreTotals(long initial, long externalIn, long externalOut)
    { InitialMoney = initial; ExternalIn = externalIn; ExternalOut = externalOut; }
    public EconomyTransaction Begin(long tick) => new(this, items, tick);

    public void Validate()
    {
        long money = 0;
        foreach (var a in Accounts.Values)
        {
            if (a.Balance < 0 || a.Holds.Values.Any(x => x <= 0) || a.Available < 0)
                throw new InvalidOperationException("I02: invalid account or money hold");
            money = checked(money + a.Balance);
        }
        if (money != checked(InitialMoney + ExternalIn - ExternalOut))
            throw new InvalidOperationException("I03: money not conserved");
        foreach (var i in Inventories.Values)
        {
            if (i.Capacity < 0 || i.Stock.Any(x => x.Value < 0 || !items.ContainsKey(x.Key)) ||
                i.Reservations.Values.Any(x => x.Quantity <= 0 || !items.ContainsKey(x.Item)) ||
                i.CapacityHolds.Values.Any(x => x <= 0) ||
                i.Stock.Keys.Concat(i.Reservations.Values.Select(x => x.Item)).Distinct()
                    .Any(item => i.Reserved(item) > i.Count(item)) ||
                checked(i.Occupied(items) + i.Incoming) > i.Capacity)
                throw new InvalidOperationException("I04/I06: invalid inventory or reservation");
        }
    }

    internal Action<long>? StockChanged { get; set; }
    internal void Commit(EconomyTransaction tx)
    {
        // All arithmetic, resource checks and ledger creation have already succeeded.
        foreach (var pair in tx.AccountChanges) Accounts[pair.Key] = pair.Value;
        foreach (var pair in tx.InventoryChanges)
        {
            Inventories[pair.Key] = pair.Value;
            StockChanged?.Invoke(pair.Key);
        }
        ExternalIn = tx.ExternalInAfter;
        ExternalOut = tx.ExternalOutAfter;
        AppendLedger(tx.LedgerChanges);
    }
}

internal sealed partial class EconomyTransaction
{
    private readonly EconomyStore _store;
    private readonly IReadOnlyDictionary<string, ItemDefinition> _items;
    private readonly long _tick;
    private bool _committed;
    internal Dictionary<long, MoneyAccount> AccountChanges { get; } = [];
    internal Dictionary<long, Inventory> InventoryChanges { get; } = [];
    internal List<LedgerEntry> LedgerChanges { get; } = [];
    internal long ExternalInAfter { get; private set; }
    internal long ExternalOutAfter { get; private set; }
    public EconomyTransaction(EconomyStore store, IReadOnlyDictionary<string, ItemDefinition> items, long tick)
    {
        _store = store; _items = items; _tick = tick;
        ExternalInAfter = store.ExternalIn; ExternalOutAfter = store.ExternalOut;
    }
    private void EnsureOpen()
    { if (_committed) throw new InvalidOperationException("Transaction already committed"); }
    private MoneyAccount Account(long id)
    {
        EnsureOpen();
        if (!AccountChanges.TryGetValue(id, out var a))
        {
            if (!_store.Accounts.TryGetValue(id, out var original)) throw new RuleViolation("NotAvailable");
            AccountChanges.Add(id, a = original.Copy());
        }
        return a;
    }
    private Inventory Inventory(long id)
    {
        EnsureOpen();
        if (!InventoryChanges.TryGetValue(id, out var i))
        {
            if (!_store.Inventories.TryGetValue(id, out var original)) throw new RuleViolation("NotAvailable");
            InventoryChanges.Add(id, i = original.Copy());
        }
        return i;
    }
    private static void Positive(long quantity)
    { if (quantity <= 0) throw new RuleViolation("InvalidQuantity"); }
    private long Volume(string item, long quantity)
    {
        Positive(quantity);
        if (!_items.TryGetValue(item, out var definition)) throw new RuleViolation("UnknownItem");
        return checked(definition.UnitVolume * quantity);
    }
    private void CheckSpace(Inventory inv, long volume)
    {
        if (checked(inv.Occupied(_items) + inv.Incoming + volume) > inv.Capacity)
            throw new RuleViolation("NoCapacity");
    }
    public void CreateAccount(long id, string kind)
    {
        EnsureOpen();
        if (_store.Accounts.ContainsKey(id) || AccountChanges.ContainsKey(id)) throw new RuleViolation("DuplicateAccount");
        AccountChanges.Add(id, new MoneyAccount(id, kind, 0));
    }
    public void CreateInventory(long id, long owner, Cell position, long capacity)
    {
        EnsureOpen(); Positive(capacity);
        if (_store.Inventories.ContainsKey(id) || InventoryChanges.ContainsKey(id)) throw new RuleViolation("DuplicateInventory");
        InventoryChanges.Add(id, new Inventory(id, owner, position, capacity));
    }
    public long FreeVolume(long id,long unitVolume,long maximum){var i=Inventory(id);return Math.Min(maximum,Math.Max(0,i.Capacity-i.Occupied(_items)-i.Incoming)/unitVolume);}
    public (long Normal,long Excess) ReceiveForecast(long inventory,string item,long quantity,OverflowLot lot)
    {
        Positive(quantity);var i=Inventory(inventory);long normal=Math.Min(quantity,Math.Max(0,i.Capacity-i.Occupied(_items)-i.Incoming)/_items[item].UnitVolume);
        if(normal>0)AddStock(inventory,item,normal);
        long excess=quantity-normal;if(excess>0)i.Overflow.Add(lot.Id,lot with{Quantity=excess});return(normal,excess);
    }
    public void WithdrawOverflow(long inventory,long lotId,long quantity)
    {
        Positive(quantity);var i=Inventory(inventory);if(!i.Overflow.TryGetValue(lotId,out var lot)||quantity>lot.Quantity)throw new RuleViolation("OverflowUnavailable");
        if(quantity==lot.Quantity)i.Overflow.Remove(lotId);else i.Overflow[lotId]=lot with{Quantity=lot.Quantity-quantity};
    }
    public void UpdateOverflow(long inventory,OverflowLot lot)=>Inventory(inventory).Overflow[lot.Id]=lot;
    public void SetCapacity(long id, long capacity)
    {
        if(capacity<0)throw new RuleViolation("InvalidCapacity"); var inventory = Inventory(id);
        if (checked(inventory.Occupied(_items) + inventory.Incoming) > capacity) throw new RuleViolation("NoCapacity");
        inventory.Capacity = capacity;
    }
    public void CreditExternal(long id, long amount, string reason)
    {
        Positive(amount);
        var a = Account(id);
        a.Balance = checked(a.Balance + amount);
        ExternalInAfter = checked(ExternalInAfter + amount);
        LedgerChanges.Add(new(_tick, 0, id, amount, reason));
        Withhold(a,amount,reason);
    }
    public void DebitExternal(long id, long amount, string reason, string? hold = null)
    {
        Positive(amount); var a = Account(id);
        Charge(a, amount, hold);
        a.Balance = checked(a.Balance - amount);
        ExternalOutAfter = checked(ExternalOutAfter + amount);
        LedgerChanges.Add(new(_tick, id, 0, amount, reason));
    }
    public void HoldMoney(long id, string hold, long amount)
    {
        Positive(amount);
        var a = Account(id);
        if (a.Holds.ContainsKey(hold)) throw new RuleViolation("DuplicateReservation");
        if (a.Available < amount) throw new RuleViolation("NoMoney");
        a.Holds.Add(hold, amount);
    }
    public void ReleaseMoney(long id, string hold)
    { if (!Account(id).Holds.Remove(hold)) throw new RuleViolation("MissingReservation"); }
    public void Pay(long from, long to, long amount, string reason, string? hold = null)
    {
        Positive(amount);
        if (from == to) throw new RuleViolation("SameAccount");
        var debit = Account(from); var credit = Account(to);
        Charge(debit, amount, hold);
        debit.Balance = checked(debit.Balance - amount);
        credit.Balance = checked(credit.Balance + amount);
        LedgerChanges.Add(new(_tick, from, to, amount, reason));
        // Обе проводки и дробная часть живут в копиях счетов до Commit.
        Withhold(credit,amount,reason,from);
    }
    private static void Charge(MoneyAccount debit, long amount, string? hold)
    {
        if (hold is null)
        { if (debit.Available < amount) throw new RuleViolation("NoMoney"); }
        else
        {
            if (!debit.Holds.TryGetValue(hold, out var held) || held < amount) throw new RuleViolation("NoMoneyReserved");
            if (held == amount) debit.Holds.Remove(hold); else debit.Holds[hold] = checked(held - amount);
        }
    }
    private void Withhold(MoneyAccount credit,long amount,string reason,long from=0)
    {
        if(_store.Industry is not {} rules)return;
        string taxReason;
        (long tax,int carry) deduction;
        if(credit.Kind=="Participant" && Taxable(reason,rules))
        {
            taxReason=rules.City==null?"SalesTax":"EnterpriseIncomeTax";
            deduction=rules.TaxOn(amount,credit.TaxCarry,_store.IsBusinessSale(from,credit.Id,reason));
        }
        else if(rules.City is {} city && credit.Kind=="WagesSink" && Earnings(reason) is {} source)
        {
            taxReason="ResidentIncomeTax:"+source;
            deduction=IndustrialRules.Withhold(amount,city.IncomeTax,credit.TaxCarry);
        }
        else return;
        var (tax,carry)=deduction;
        credit.TaxCarry=carry;
        if(tax>0)Pay(credit.Id,_store.Treasury,tax,taxReason);
    }
    internal static string? Earnings(string reason)=>reason switch
    {
        "RemotePay"=>"Remote",
        "OfficePay" or "UtilityPay" or "SocialPay"=>"Municipal",
        "Wages" or "LogisticsWages" or "RoadWages" or "EquipmentTravelWages" or "HandlingWages"=>"Private",
        _ when reason.StartsWith("ServiceDriverWages:",StringComparison.Ordinal)=>"Private",
        _=>null
    };
    internal static bool Taxable(string reason,IndustrialRules rules)=>reason is "ShopPurchase" or "WholesalePayment" or "CapitalSettlement"
        or "KitPayment" or "InstitutionPurchase" or "DurablePurchase" or "ResidentPurchase" or "ProvincialOutputPurchase" or "DeliveryPayment" or "PickupPayment"
        || rules.City!=null && (reason is "MunicipalFood" or "MunicipalShiftPay" or "RoadOrderReward"
            || reason.StartsWith("ServicePayment:",StringComparison.Ordinal)
            || reason.StartsWith("RoadRevenue:",StringComparison.Ordinal));
    public void AddStock(long id, string item, long quantity)
    {
        long volume = Volume(item, quantity); var inv = Inventory(id);
        CheckSpace(inv, volume);
        inv.Stock[item] = checked(inv.Count(item) + quantity);
    }
    public void RemoveFreeStock(long id, string item, long quantity, Inventory? target=null,bool retainRemainder=false)
    {
        _ = Volume(item, quantity); var inv = Inventory(id);
        if (inv.Free(item) < quantity) throw new RuleViolation("NoStock");
        inv.Stock[item] = checked(inv.Count(item) - quantity);
        if (inv.Stock[item] == 0) inv.Stock.Remove(item);
        inv.TakeBoxes(item,quantity,"",target,null,_items,retainRemainder);
    }
    public void MoveStock(long source, long destination, string item, long quantity,bool retainRemainder=false)
    {
        if (source == destination) throw new RuleViolation("SameInventory");
        var dest=Inventory(destination);
        RemoveFreeStock(source,item,quantity,dest,retainRemainder);
        dest.Stock[item]=checked(dest.Count(item)+quantity);
        CheckSpace(dest,0);
    }
    public void ReserveStock(long id, string reservation, string item, long quantity,bool looseOnly=false)
    {
        _ = Volume(item, quantity); var inv = Inventory(id);
        if (inv.Reservations.ContainsKey(reservation)) throw new RuleViolation("DuplicateReservation");
        if (inv.Free(item) < quantity) throw new RuleViolation("NoStock");
        if(looseOnly && inv.Free(item)-inv.Packed(item,"")<quantity)throw new RuleViolation("UnpackFirst");
        if(!looseOnly)inv.TakeBoxes(item,quantity,"",null,reservation,_items);
        inv.Reservations.Add(reservation, new(item, quantity));
    }
    public void ConsumeReserved(long id, string reservation, long quantity,Inventory? target=null)
    {
        Positive(quantity); var inv = Inventory(id);
        if (!inv.Reservations.TryGetValue(reservation, out var reserved) || reserved.Quantity < quantity)
            throw new RuleViolation("NoStockReserved");
        inv.Stock[reserved.Item] = checked(inv.Count(reserved.Item) - quantity);
        if (inv.Stock[reserved.Item] == 0) inv.Stock.Remove(reserved.Item);
        inv.TakeBoxes(reserved.Item,quantity,reservation,target,null,_items);
        if (reserved.Quantity == quantity) inv.Reservations.Remove(reservation);
        else inv.Reservations[reservation] = reserved with { Quantity = checked(reserved.Quantity - quantity) };
    }
    public void ReleaseStock(long id, string reservation)
    {
        var inv=Inventory(id);
        if (!inv.Reservations.Remove(reservation)) throw new RuleViolation("MissingReservation");
        if(inv.Boxes!=null)
            for(int i=0;i<inv.Boxes.Count;i++)
                if(inv.Boxes[i].Hold==reservation)inv.Boxes[i]=inv.Boxes[i] with {Hold=""};
    }
    public void ReserveCapacity(long id, string hold, string item, long quantity)
        => ReserveCapacityVolume(id,hold,Volume(item,quantity));
    public void ReserveCapacityVolume(long id,string hold,long volume)
    {
        Positive(volume);var inv = Inventory(id);
        if (inv.CapacityHolds.ContainsKey(hold)) throw new RuleViolation("DuplicateReservation");
        CheckSpace(inv, volume); inv.CapacityHolds.Add(hold, volume);
    }
    public void ReleaseCapacity(long id, string hold)
    { if (!Inventory(id).CapacityHolds.Remove(hold)) throw new RuleViolation("MissingReservation"); }
    public void ReserveAdditionalStock(long id,string hold,string item,long quantity)
    {
        _=Volume(item,quantity);var inv=Inventory(id);
        if(inv.Free(item)<quantity)throw new RuleViolation("NoStock");
        inv.TakeBoxes(item,quantity,"",null,hold,_items);
        if(inv.Reservations.TryGetValue(hold,out var old))
        {if(old.Item!=item)throw new RuleViolation("WrongItem");inv.Reservations[hold]=old with {Quantity=checked(old.Quantity+quantity)};}
        else inv.Reservations.Add(hold,new(item,quantity));
    }
    public void ReserveAdditionalCapacity(long id,string hold,string item,long quantity)
    {
        long volume=Volume(item,quantity);var inv=Inventory(id);CheckSpace(inv,volume);
        inv.CapacityHolds[hold]=checked(inv.CapacityHolds.GetValueOrDefault(hold)+volume);
    }
    public void ReleaseCapacityVolume(long id,string hold,string item,long quantity)
    {
        long volume=Volume(item,quantity);var inv=Inventory(id);
        if(!inv.CapacityHolds.TryGetValue(hold,out long old)||old<volume)throw new RuleViolation("NoCapacityReserved");
        if(old==volume)inv.CapacityHolds.Remove(hold);else inv.CapacityHolds[hold]=checked(old-volume);
    }
    public void ReceiveReservedCapacity(long id, string hold, string item, long quantity)
    {
        long volume = Volume(item, quantity); var inventory = Inventory(id);
        if (!inventory.CapacityHolds.TryGetValue(hold, out long reserved) || reserved < volume)
            throw new RuleViolation("NoCapacityReserved");
        if (reserved == volume) inventory.CapacityHolds.Remove(hold);
        else inventory.CapacityHolds[hold] = checked(reserved - volume);
        AddStock(id, item, quantity);
    }
    public void Commit()
    {
        if (_committed) throw new InvalidOperationException("Transaction already committed");
        _store.Commit(this); _committed = true;
    }
}
