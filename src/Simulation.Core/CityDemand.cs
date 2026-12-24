using System.Collections.Immutable;

namespace Simulation.Core;

public sealed record CityDemandRules(int WagePercent = 40, bool DynamicShare = false, int PeriodTicks = 120,
    int AidPercent = 3, int ReserveLimit = 4, bool TargetedAid = true, int PricePercent = 110,
    int PeoplePerPortion = 4, int DairyPercent = 55, int AidPricePercent = 100)
{
    internal void Validate(bool industrialExchange)
    {
        if (WagePercent is < 0 or > 100 || PeriodTicks is < 10 or > 10000 || AidPercent is < 0 or > 25 ||
            ReserveLimit is < 0 or > 1000 || PricePercent < 50 || PricePercent > (industrialExchange ? 175 : 150) || PeoplePerPortion is < 1 or > 100 ||
            DairyPercent is < 1 or > 100 || AidPricePercent is < 50 or > 120)
            throw new ArgumentException("Invalid city demand rules");
    }
}

public sealed record CityOrder(string ItemId, long Quantity, long UnitPriceMinor, bool Municipal);
public sealed record CityDemandView(long BudgetMinor, long AidBudgetMinor, long Reserve, long Unmet,
    long ExpiresAtTick, long ResidentPaidMinor, long AidPaidMinor, long EarnedMinor, long ResidentConsumed,
    long AidConsumed, long Need, long FundedMinor, long AidPurchased, ImmutableArray<CityOrder> Offers,
    long FurniturePurchased, long Missed, long Targeted, long IncomeOutsideBudgetMinor);

// Остаток помощи находится у получателя программы, вне товарных запасов продавца.
internal sealed record CityBasket(long Earned = 0, long Funded = 0, long Remainder = 0, long Paid = 0,
    long AidPaid = 0, long AidBudget = 0, long Reserve = 0, long Need = 0, long Unmet = 0,
    long Targeted = 0, long ResidentConsumed = 0, long AidConsumed = 0, long Furniture = 0,
    long Missed = 0, long DairyLeft = 0, long DessertLeft = 0, long DurableLeft = 0);

public sealed partial class SimulationEngine
{
    private CityBasket? _basket;
    private const string FoodHold = "city-food";
    private const string BasketHold = "city-residents";
    private static readonly string[] CityItems = ["bread", "cheese", "curd", "cream", "pastry", "furniture"];
    private long Earned(CityBasket b) => checked(_economy.Accounts[_wages].Balance + b.Paid + (_town?.Facts?.DurablePaid ?? 0));
    private static long Portion(long value, int percent) => checked((long)((Int128)value * percent / 100));

    public CityDemandView? CityDemand
    {
        get
        {
            if (_basket is not { } b || EconomyRules.CityDemand is not { } rules) return null;
            var offers = ImmutableArray.CreateBuilder<CityOrder>();
            foreach (string id in CityItems)
            {
                if (CityQuote(id, false, b, rules) is { } household) offers.Add(household);
                if (CityQuote(id, true, b, rules) is { } aid) offers.Add(aid);
            }
            return new(b.Funded - b.Paid - (_town?.Expired??0), b.AidBudget, b.Reserve, b.Unmet,
                Tick - Tick % rules.PeriodTicks + rules.PeriodTicks, b.Paid, b.AidPaid, Earned(b),
                b.ResidentConsumed, b.AidConsumed, b.Need, b.Funded, b.AidConsumed + b.Reserve,
                offers.ToImmutable(), b.Furniture, b.Missed, b.Targeted, _town?.Facts == null ? b.Earned - b.Funded : _town.Living!.Savings);
        }
    }

    private CityOrder? CityQuote(string item, bool aid, CityBasket b, CityDemandRules r)
    {
        if (_town!=null || !_items.TryGetValue(item, out var product)) return null;
        long limit = item switch
        {
            "bread" => b.Unmet,
            "cheese" or "curd" => aid ? b.Unmet : Math.Min(b.DairyLeft, b.Unmet),
            "cream" or "pastry" when !aid => Math.Min(b.DessertLeft, b.Unmet),
            "furniture" when !aid => b.DurableLeft,
            _ => 0
        };
        if (aid) limit = Math.Min(limit, Math.Min(b.Targeted, (r.TargetedAid ? b.Targeted : 0) + r.ReserveLimit - b.Reserve));
        if (limit <= 0) return null;
        long price = Math.Max(1, Portion(product.BasePriceMinor, aid ? r.AidPricePercent : r.PricePercent));
        long available = aid ? b.AidBudget : b.Funded - b.Paid;
        long quantity = Math.Min(limit, available / price);
        return quantity > 0 ? new(item, quantity, price, aid) : null;
    }

    private void RefreshCityDemand()
    {
        if (_config.Economy?.CityDemand is not { } r || Tick % r.PeriodTicks != 0) return;
        if(_town!=null){RenewBudgets(_town,r);return;}
        var old = _basket ?? new();
        long earned = Earned(old);
        long income = earned - old.Earned;
        int share = r.DynamicShare ? (int)Math.Clamp(30 + income / Math.Max(1, _population), 20L, 80L) : r.WagePercent;
        // Копейки от деления не теряются даже при нескольких очень маленьких выплатах.
        Int128 allocation = (Int128)income * share + old.Remainder;
        long funded = checked(old.Funded + (long)(allocation / 100));
        long need = _population / r.PeoplePerPortion + (_population % r.PeoplePerPortion == 0 ? 0 : 1);
        long vulnerable = Math.Min(need, _unemployed / r.PeoplePerPortion + (_unemployed % r.PeoplePerPortion == 0 ? 0 : 1));
        long issued = Math.Min(old.Reserve, vulnerable);
        long target = vulnerable - issued;
        // Сначала выдача имеющегося резерва. Даже при богатой казне город
        // не может перехватить большую часть покупок у домохозяйств.
        long free = checked(_economy.Accounts[_treasury].Available + old.AidBudget);
        long cap = Math.Max(0, Portion(earned, 8) - old.AidPaid);
        long aid = target == 0 || !r.TargetedAid && old.Reserve - issued >= r.ReserveLimit ? 0 :
            Math.Min(Portion(free, r.AidPercent), cap);
        var next = old with
        {
            Earned = earned, Funded = funded, Remainder = (long)(allocation % 100),
            AidBudget = aid, Need = checked(old.Need + need), Unmet = need - issued,
            Targeted = target, Reserve = old.Reserve - issued, AidConsumed = checked(old.AidConsumed + issued),
            Missed = checked(old.Missed + old.Unmet), DairyLeft = Math.Max(1, Portion(need, r.DairyPercent)),
            DessertLeft = income > 0 ? need / 4 : 0,
            DurableLeft = Tick / r.PeriodTicks % 10 == 0 && income > 0 ? 1 : 0
        };
        var tx = _economy.Begin(Tick);
        if (old.Funded > old.Paid) tx.ReleaseMoney(_wages, BasketHold);
        if (old.AidBudget > 0) tx.ReleaseMoney(_treasury, FoodHold);
        if (funded > old.Paid) tx.HoldMoney(_wages, BasketHold, funded - old.Paid);
        if (aid > 0) tx.HoldMoney(_treasury, FoodHold, aid);
        tx.Commit();
        _basket = next;
        if (issued > 0) Emit("FoodReserveIssued", quantity: issued);
        if (Tick > 0) Emit("CityDemandRenewed", quantity: need, money: funded - old.Funded);
    }

    private void SellCityGoods(ActorState actor, CommandEnvelope command, long shopInventory = 0)
    {
        var a = command.Action;
        if (shopInventory == 0) RequireIdle(actor);
        if (a.OfferId is not (1 or 2) || _basket is not { } b || EconomyRules.CityDemand is not { } r)
            throw new RuleViolation("NotAvailable");
        if (a.Quantity <= 0 || a.UnitPriceMinor < 0) throw new RuleViolation("InvalidQuantity");
        if (shopInventory == 0) RequireActionLocation(actor, a);
        bool aid = a.OfferId == 2;
        if (CityQuote(a.ItemId, aid, b, r) is not { } quote || quote.UnitPriceMinor < a.UnitPriceMinor)
            throw new RuleViolation("NotAvailable");
        long quantity = Math.Min(a.Quantity, quote.Quantity);
        RequireProvincialSale(actor.Id, a.ItemId, quantity);
        long amount = checked(quantity * (shopInventory == 0 ? quote.UnitPriceMinor : a.UnitPriceMinor));
        long final = checked(_flows[a.ItemId].FinalUse + quantity);
        // Личная покупка и выдача помощи закрывают одну общую потребность.
        // Остаток разрешено отложить только в ограниченный городской запас.
        long reserved = aid ? Math.Min(quantity, r.ReserveLimit - b.Reserve) : 0;
        long durable = a.ItemId == "furniture" ? quantity : 0;
        long eaten = quantity - reserved - durable;
        var next = b with
        {
            Paid = checked(b.Paid + (aid ? 0 : amount)), AidPaid = checked(b.AidPaid + (aid ? amount : 0)),
            AidBudget = b.AidBudget - (aid ? amount : 0), Reserve = b.Reserve + reserved,
            Unmet = b.Unmet - eaten, Targeted = Math.Min(b.Unmet - eaten, b.Targeted - (aid ? quantity : 0)),
            AidConsumed = checked(b.AidConsumed + (aid ? eaten : 0)),
            ResidentConsumed = checked(b.ResidentConsumed + (aid ? 0 : eaten)),
            DairyLeft = b.DairyLeft - (!aid && a.ItemId is "cheese" or "curd" ? quantity : 0),
            DessertLeft = b.DessertLeft - (a.ItemId is "cream" or "pastry" ? quantity : 0),
            Furniture = checked(b.Furniture + durable), DurableLeft = b.DurableLeft - durable
        };
        string reason = aid ? "MunicipalFood" : "ResidentPurchase";
        var tx = _economy.Begin(Tick);
        tx.RemoveFreeStock(shopInventory == 0 ? actor.Inventory : shopInventory, a.ItemId, quantity);
        tx.Pay(aid ? _treasury : _wages, actor.Account, amount, reason, aid ? FoodHold : BasketHold);
        tx.Commit();
        _flows[a.ItemId].FinalUse = final;
        _basket = next;
        Emit(reason, actor.Id, a.OfferId, a.ItemId, quantity, amount, command: command.CommandId);
        if (reserved > 0) Emit("FoodReserveStored", item: a.ItemId, quantity: reserved);
    }

    private void ValidateCityDemand()
    {
        if(_town!=null)CheckCommunity(_town);
        if (_config.Economy?.CityDemand is not { } r)
        {
            if (_basket is not null) throw new InvalidOperationException("Unexpected basket");
            return;
        }
        if (_basket is not { } b || b.Earned < 0 || b.Earned > Earned(b) || b.Funded > b.Earned ||
            b.Paid < 0 || b.Paid > b.Funded || b.AidPaid < 0 || b.AidBudget < 0 || b.Remainder is < 0 or >= 100 ||
            b.Reserve < 0 || b.Reserve > r.ReserveLimit || b.Unmet < 0 || b.Targeted < 0 || b.Targeted > b.Unmet ||
            b.Missed < 0 || b.ResidentConsumed < 0 || b.AidConsumed < 0 || b.Furniture < 0 ||
            b.DairyLeft < 0 || b.DessertLeft < 0 || b.DurableLeft is < 0 or > 1 ||
            b.Need != checked(b.ResidentConsumed + b.AidConsumed + b.Missed + b.Unmet + (_town?.Living?.ExtraPortions??0)) ||
            _economy.Accounts[_wages].Holds.GetValueOrDefault(BasketHold) != b.Funded - b.Paid - (_town?.Expired??0) ||
            _economy.Accounts[_treasury].Holds.GetValueOrDefault(FoodHold) != b.AidBudget)
            throw new InvalidOperationException("Unbalanced city basket");
    }

    private void ValidateSavedBasket(Dictionary<(long, string), long> holds)
    {
        if (_basket is not { } b)
        {
            if (_flows.Values.Any(f => f.FinalUse != 0) || _config.Economy?.CityDemand is not null)
                throw new CheckpointException("MissingCityDemand");
            return;
        }
        ValidateCityDemand();
        if (b.Funded > b.Paid+(_town?.Expired??0)) holds.Add((_wages, BasketHold), b.Funded - b.Paid-(_town?.Expired??0));
        if (b.AidBudget > 0) holds.Add((_treasury, FoodHold), b.AidBudget);
        var purchases = _events.Where(e => e.Type is "MunicipalFood" or "ResidentPurchase" or "DurablePurchase" or "InstitutionPurchase" or "InstitutionImport").ToArray();
        if (_economy.Ledger.Where(l => l.DebitAccount == _wages).Sum(l => l.AmountMinor) != b.Paid + _economy.WageTax + (_town?.Facts?.DurablePaid ?? 0) ||
            _economy.Ledger.Where(l => l.Reason == "MunicipalFood" && l.DebitAccount == _treasury).Sum(l => l.AmountMinor) != b.AidPaid ||
            _flows.Values.Any(f => f.FinalUse < 0 || f.FinalUse != purchases.Where(e => e.ItemId == f.Id).Sum(e => e.Quantity)) ||
            _flows.Values.Sum(f => f.FinalUse) != checked(b.ResidentConsumed + (_town?.Facts?.DurableLocal ?? 0) +
                (_town?.Facts?.Procurement?.Facilities.Sum(x=>x.Local+x.Imported) ?? 0) - (_town?.Consumers?.Imported ?? 0) + b.AidConsumed + b.Reserve + b.Furniture))
            throw new CheckpointException("InvalidCityPurchases");
    }
}
