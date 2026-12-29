namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Покупки из сбережений проходят мимо BasketHold и статистики регулярной корзины.
    private void ShopFromSavings(CommunityData town, CityPolicy policy, CityDemandRules limits,
        ILookup<string,Shelf> shelves)
    {
        var state = town.Facts!;
        var living = town.Living!;
        long limit = policy.DurableBudgetMinor * _population + state.BudgetCarry;
        state.BudgetCarry = limit % policy.ReferencePopulation;
        long available = Math.Min(state.PreviousSavings,_economy.Accounts[_wages].Available);
        long budget = Math.Min(available,limit/policy.ReferencePopulation);
        long original = budget;
        int offset=policy.DurableWait==0 ? 0 : (int)((Tick/policy.DurablePeriod-1)%policy.Durables.Length);
        for (int position=0;position<policy.Durables.Length;position++)
        {
            int i=(position+offset)%policy.Durables.Length;
            var rule = policy.Durables[i];
            string item = rule.Item;
            long scale = rule.Quantity * _population + state.DurableCarry[i];
            state.DurableCarry[i] = scale % policy.ReferencePopulation;
            long need = scale / policy.ReferencePopulation;
            if (need == 0) continue;
            long left = need, local = 0, cost = 0, deals = 0;
            long basis = _items[item].BasePriceMinor;
            long ceiling = Portion(basis,limits.PricePercent);
            long? door = ConsumerImportPrice(item,Tick);
            long cap = Math.Min(ceiling,door ?? long.MaxValue);
            var offers = shelves[item].Select(x => new GoodsOffer(x,ListingFor(x,0).Units,0))
                .Where(x => x.Left > 0).ToArray();
            var random = new DeterministicRandom(unchecked(_config.Seed ^ ((ulong)Tick * 0x9E3779B97F4A7C15UL)
                ^ (0xDA000000UL + (uint)i)));
            while (left > 0)
            {
                var choices = offers.Where(x => x.Left > 0 && x.Shelf.Price <= Math.Min(cap,budget)).ToArray();
                if (choices.Length == 0) break;
                var seller = choices[SellerChoice.DrawConsumer(choices.Select(x => x.Shelf.Price).ToArray(),random.Next())];
                var s = seller.Shelf;
                var shop = _buildings[s.Shop];
                long units = Math.Min(left,Math.Min(seller.Left,budget/s.Price));
                if (choices.Length > 1) units = 1;
                long amount = units*s.Price;
                var tx = _economy.Begin(Tick);
                tx.RemoveFreeStock(shop.Input,item,units);
                tx.Pay(_wages,_actors[shop.Owner].Account,amount,"DurablePurchase");
                tx.Commit();
                _flows[item].FinalUse += units;
                seller.Left -= units;
                state.DurableLocal += units;
                left -= units;
                local += units;
                cost += amount;
                budget -= amount;
                deals++;
                Emit("DurablePurchase",shop.Owner,s.Shop,item,units,amount);
                ShelfSale(s,units,amount);
            }

            ObserveLocal("durable",item,left,cap,budget);
            long imported = door is {} price && price <= ceiling ? HouseholdStock(item,Math.Min(left,budget/price)) : 0;
            long paid = imported * (door ?? 0);
            if (imported > 0)
            {
                var tx = _economy.Begin(Tick);
                tx.DebitExternal(_wages,paid,"DurableImport");
                tx.Commit();
                WithdrawHouseholdStock(item,imported);
                Emit("DurableImport",item:item,quantity:imported,money:paid);
                left -= imported;
                budget -= paid;
            }
            bool affordableOffer = door <= ceiling && HouseholdStock(item,1)>0 || offers.Any(o => o.Left > 0 && o.Shelf.Price <= cap);
            long money = affordableOffer ? left : 0;
            long dear = !affordableOffer && (door > ceiling || offers.Any(o => o.Left > 0)) ? left : 0;
            long absent = left-money-dear;
            var flow = new ConsumerFlow(item,need,need*basis,local,cost,deals,imported,paid,imported>0?1:0,
                NoStock:absent,TooDear:dear,NoMoney:money);
            state.Purchases = state.Purchases.SetItem(i,state.Purchases[i].Add(flow));
            if (left > 0)
                Emit("DurableMiss",item:item,quantity:left,reason:money > 0 ?
                    (available > original ? "NoBudget" : "NoMoney") : dear > 0 ? "Price" :
                    shelves.Contains(item) ? "NoStock" : "NoLocalOffer");
        }
        long spent = original-budget;
        state.DurablePaid += spent;
        living.Savings -= spent;
        Emit("DurableWindow",quantity:original,money:spent);
    }

    private void ValidateCityAccounts(CommunityData town, bool restoring)
    {
        if ((town.Facts == null) != (Policy == null)) throw new CheckpointException("InvalidCityPolicy");
        if (town.Facts is not {} state || Policy is not {} p) return;
        var basket = EconomyRules.Industry!.City!.Consumer!.Basket;
        if (state.RecheckOrders && town.Consumers!.Active.IsDefaultOrEmpty ||
            state.QuotaCarry.Length != basket.Length || state.CurrentNeeds.Length != basket.Length ||
            state.QuotaCarry.Any(x => x is < 0 or >= 100) || state.CurrentNeeds.Any(x => x < 0) ||
            state.DurableCarry.Length != p.Durables.Length || state.Purchases.Length != p.Durables.Length ||
            state.DurableCarry.Any(x => x < 0 || x >= p.ReferencePopulation) ||
            state.BudgetCarry < 0 || state.BudgetCarry >= p.ReferencePopulation ||
            state.PrivateTicks.Length != 6 || state.PrivateTicks.Any(x => x < 0) ||
            state.CivicTicks.Length != 4 || state.CivicPending.Length != 4 ||
            state.CivicTicks.Any(x => x < 0) || state.CivicPending.Any(x => x < 0) ||
            state.DurablePaid != state.Purchases.Sum(x => x.LocalMinor+x.ImportMinor) ||
            state.DurableLocal != state.Purchases.Sum(x => x.LocalUnits) || state.Purchases.Any(x => !x.Balanced()) ||
            state.MigrationCarry is <= -1000000 or >= 1000000 || state.Scores.Length > p.SmoothingTicks/100 ||
            state.Scores.Any(x => x is < 0 or > 100) || town.Jobs[0] > state.RemoteCapacity ||
            state.MunicipalCapacity.Length != 3 || town.Jobs.Skip(1).Where((x,i) => x > state.MunicipalCapacity[i]).Any())
            throw new CheckpointException("InvalidCityAccounts");
        CheckInstitutions(state,restoring);
        ValidateKit(restoring);
        if (!restoring) return;
        var jobs = EconomyRules.Industry.Split(p.Development != null && p.Migration ? _population : _config.Population);
        if (state.RemoteCapacity != jobs[0] || !state.MunicipalCapacity.SequenceEqual(jobs[1..4]) ||
            EventsOfType("DurableWindow").Any(e => e.Tick % p.DurablePeriod != 0 || e.AmountMinor > e.Quantity))
            throw new CheckpointException("InvalidCityLimits");
        for (int i = 0; i < state.Purchases.Length; i++)
        {
            var row = state.Purchases[i];
            var imports = EventsOfType("DurableImport").Where(x => x.ItemId == row.Item).ToArray();
            var local = EventsOfType("DurablePurchase").Where(x => x.ItemId == row.Item).ToArray();
            if (row.Item != p.Durables[i].Item || imports.Length != row.ImportDeals || local.Length != row.LocalDeals ||
                imports.Sum(x => x.AmountMinor) != row.ImportMinor || imports.Sum(x => x.Quantity) != row.ImportUnits ||
                local.Sum(x => x.AmountMinor) != row.LocalMinor || local.Sum(x => x.Quantity) != row.LocalUnits ||
                imports.Any(x => x.AmountMinor != x.Quantity*ConsumerImportPrice(row.Item,x.Tick)))
                throw new CheckpointException("InvalidDurablePurchase");
        }
    }
}
