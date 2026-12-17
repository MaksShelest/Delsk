using Simulation.Core;

namespace Agents.Algorithmic;

public sealed partial class AlgorithmicController
{
    // Покупатели используют одну и ту же корзину. Предложения о замене
    // не суммируются, цена и объём заново проверяются после поездки.
    private static CityOrder? CityBid(ControllerObservation o, string product) =>
        o.CityDemand?.Offers.Where(b => b.ItemId == product && b.Quantity > 0)
            .OrderByDescending(b => b.UnitPriceMinor).ThenBy(b => b.Municipal).FirstOrDefault();

    private static GameAction SellToCity(CityOrder bid, long quantity) =>
        new(ActionKind.SellCityGoods,ItemId:bid.ItemId,Quantity:Math.Min(quantity,bid.Quantity),
            UnitPriceMinor:bid.UnitPriceMinor,OfferId:bid.Municipal ? 2 : 1);

    // Доступно также на пути выбора внешнего советника. При изменении
    // предъявленного количества у модели больше нет прежнего плана.
    private IEnumerable<Candidate> CitySaleCandidates(ControllerObservation o)
    {
        if (o.CityDemand is null || o.ProductionContent is null || HasObligations(o)) yield break;
        foreach (var stock in Carrier(o).Stock)
        {
            long quantity = stock.Quantity - stock.Reserved;
            if (quantity <= 0 || CityBid(o,stock.ItemId) is not { } bid) continue;
            var sale = At(o,o.ProductionContent.Terminal,"SellCityGoods",stock.ItemId,SellToCity(bid,quantity));
            yield return sale with { Score = 175000 + Math.Min(quantity,bid.Quantity)*bid.UnitPriceMinor };
        }
    }

    // Предприятие сначала завершает первую продажу своего стартового товара.
    // Мельница может переработать часть муки в хлеб в том же цехе.
    // Вне технологического цикла мука всегда остаётся на физическом складе.
    private Candidate? Bakery(ControllerObservation o, EnterpriseView mill, ControllerInventory input,
        ControllerInventory output, long funds)
    {
        const string product = "bread";
        const string raw = "flour";
        var bag = Carrier(o);
        var terminal = o.ProductionContent!.Terminal;
        long sale = Free(bag,product);
        var city = CityBid(o,product);
        var capital = o.CapitalOffers.Where(a => a.ItemId == product && a.RemainingQuantity > 0 &&
            (a.ExpiresAtTick is null || a.ExpiresAtTick > o.Tick))
            .OrderByDescending(a => a.UnitPriceMinor).ThenBy(a => a.Id).ToArray();
        if (sale > 0)
        {
            if (city is not null && city.UnitPriceMinor >= (capital.FirstOrDefault()?.UnitPriceMinor ?? 0))
                return At(o,terminal,"SellCityGoods",product,SellToCity(city,sale));
            if (capital.FirstOrDefault() is { } order)
                return At(o,terminal,"SellCarried",product,new(ActionKind.SellAvailableToCapital,
                    ItemId:product,Quantity:Math.Min(order.RemainingQuantity,sale),OfferId:order.Id));
            if (FreeVolume(output) >= sale * Volume(o,product))
                return At(o,output.Position,"ReturnUnsold",product,StockTransfer(bag,output,product,sale).Action);
            return null;
        }
        var recipe = o.Map.Recipes.FirstOrDefault(r => r.Id == "bake_bread");
        if (recipe is null || recipe.Ingredients.Length != 1 || recipe.Ingredients[0].ItemId != raw) return null;
        long quantity = recipe.Ingredients[0].Quantity;
        long held = Free(output,product);
        // Вход брали только на одну партию. После неё возвращаем мельницу,
        // в том числе если заказ уже исполнил конкурент.
        if (mill.RecipeId == recipe.Id)
        {
            if (mill.BatchId != 0) return null;
            if (Free(input,raw) >= quantity && !mill.Enabled && funds > 0)
                return One("ResumeProduction",recipe.Id,1,new(ActionKind.SetProductionEnabled,Enterprise:mill.Id,Enabled:true));
            return null;
        }
        if (held > 0)
        {
            long take = Math.Min(held,FreeVolume(bag)/Volume(o,product));
            long demand = (city?.Quantity ?? 0) + capital.Sum(a => a.RemainingQuantity);
            if (take > 0 && demand > 0 && bag.OccupiedVolume == 0)
            {
                var trip = new List<PlanStep>();
                Move(trip,o.Participant.Position,output.Position);
                trip.Add(StockTransfer(output,bag,product,Math.Min(take,demand)));
                Move(trip,output.Position,terminal);
                return new("SellOutput",product,1,trip.ToArray());
            }
            return null;
        }
        if(o.Economics?.Industry is {} policy&&o.Retail is {} retail&&retail.Offers.Any(x=>x.Seller==Actor.Value&&
            x.Shelf.Item==product&&x.Shelf.Open&&x.Units<10)&&retail.Residents.FirstOrDefault(x=>x.ItemId==product) is {} order17)
            city=order17 with {Quantity=Math.Min(recipe.OutputQuantity,order17.Quantity*policy.FoodCarry)};
        if (mill.BatchId != 0 || !mill.Enabled || mill.CompletedBatches < 2 || city is null ||
            FreeVolume(output) < recipe.OutputQuantity*Volume(o,product) ||
            FreeVolume(input) < quantity*Volume(o,raw) || Free(output,raw) < quantity ||
            bag.OccupiedVolume > 0 || FreeVolume(bag) < quantity*Volume(o,raw) ||
            o.Development!.Preparing.Contains(mill.Id.Value) || _state.Business?.Goal == "Expansion" ||
            o.OwnSupplyRequests.Length != 0 ||
            o.OwnDeliveryContracts.Any(c => c.Supplier == Actor && c.ClosedTick is null)) return null;

        var crew = o.EmploymentGroups.Single(g => g.Id.Value == mill.Id.Value);
        long wage = Math.Max(crew.WageMinor,crew.PendingWageMinor ?? crew.WageMinor);
        long cash = WorkshopRules.Payroll(o.Economics?.Workshops,wage,recipe.RequiredStaff*recipe.FullStaffTicks)+recipe.EnergyPerBatchMinor;
        long volume = recipe.OutputQuantity*Volume(o,product);
        long trips = (volume+bag.Capacity-1)/bag.Capacity;
        long cost = cash + quantity * BasePrice(o,raw) + _state.Settings.BaseWageMinor *
            (2*HandlingTicks(o,quantity*Volume(o,raw)) + trips*2*TravelTicks(o,output.Position,terminal));
        long expected = BakeryProceeds(recipe.OutputQuantity,city.Quantity,city.UnitPriceMinor,
            capital.Sum(a => a.RemainingQuantity),BasePrice(o,product));
        if(o.Economics?.Industry is {} marketPolicy)
        {
            cost=FullBatchCost(o,recipe,mill.Level,wage)+HandlingTicks(o,quantity*Volume(o,raw))*wage;
            expected=Math.Min(expected,recipe.OutputQuantity*BasePrice(o,product));
        }
        if (cash > funds || expected <= cost) return null;
        var steps = new List<PlanStep>();
        Move(steps,o.Participant.Position,output.Position);
        steps.Add(new(new(ActionKind.SetProductionEnabled,Enterprise:mill.Id,Enabled:false)));
        steps.Add(new(new(ActionKind.SetRecipe,Enterprise:mill.Id,RecipeId:recipe.Id)));
        steps.Add(StockTransfer(output,bag,raw,quantity));
        steps.Add(StockTransfer(bag,input,raw,quantity));
        steps.Add(new(new(ActionKind.SetProductionEnabled,Enterprise:mill.Id,Enabled:true)));
        return new("BakeBread","LocalDemand",1,steps.ToArray());
    }

    internal static long BakeryProceeds(long batch,long cityQuantity,long localPrice,long outsideQuantity,long price)
    {
        long local = Math.Min(batch,cityQuantity);
        // Риск невостребованной части партии. Заказы столицы после выпуска
        // ещё неизвестны. Для остатка допускаем потерю четверти стоимости.
        long other = Math.Min(batch-local,outsideQuantity);
        return local*localPrice + other*price + (batch-local-other)*price*3/4;
    }
}
