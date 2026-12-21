using Simulation.Core;

namespace Agents.Algorithmic;

// Накопленные фактические рейсы владельца и текущая цель. Деньги до команды покупки
// остаются свободными в Core. Это лимит планирования, не второй денежный счёт.
public sealed record BusinessPlan(long Trips = 0,long Volume = 0,long OwnerTicks = 0,long Departure = 0,
    string Goal = "",long Saving = 0,Cell Site = default,int Level = 0);

public sealed partial class AlgorithmicController
{
    internal static long FreightDue(ControllerObservation o, InventoryId input,string item)
    {
        long freight = o.OwnLogistics.Where(l => l.Trip?.ItemId == item && l.Trip.Freight?.Destination == input)
            .Sum(l => Math.Max(0,l.Trip!.Quantity - l.Trip.Freight!.Received - l.Trip.Freight.Cancelled));
        if(Automates(o)&&o.Retail is {} market)
            foreach(var r in market.Routes.Where(r=>r.Plan.Stops.Skip(r.Stop).Any(s=>
                s.Actions.Any(a=>!a.Load&&a.Inventory==input.Value&&a.Item==item))))
                freight+=Free(Inventory(o,o.OwnLogistics.Single(l=>l.VehicleId==r.Vehicle).CargoInventory),item);
        // Перевозка покупки или договора уже учтена по остатку самого обязательства.
        return freight + (o.Services?.OwnOrders.Where(s => s.Active && s.Customer == o.Participant.Id &&
            s.Quote.Terms is { PurchaseId:0,ContractId:0 } t && t.Destination == input && t.ItemId == item)
            .Sum(s => o.Services.Execution?.Runs.FirstOrDefault(x => x.Run.Order == s.Id)?.Run is { } run
                ? Math.Max(0,s.Quote.Terms.Quantity-run.Delivered-run.Released-run.Returned) : s.Quote.Terms.Quantity) ?? 0);
    }

    private void Goal(ControllerObservation o,EnterpriseView e,string goal,long amount,Cell site,string reason)
    {
        var old = _state.Business!;
        _state = _state with { Business = old with { Goal = goal,Saving = amount,Level = e.Level,Site = site } };
        ResearchObserver?.Invoke(new(o.Tick,Actor.Value,old.Goal == goal ? "Review" : "Investment",goal,reason,
            Building:e.Id.Value,Actual:o.Account.AvailableMinor,Required:amount));
    }

    // Сопоставляем цену до входа с альтернативой. Для услуги товар уже наш.
    private Candidate? Procure(ControllerObservation o,ControllerInventory input,string item,long missing,long budget,long unit)
    {
        if (missing <= 0 || budget <= 0) return null;
        var bag = Carrier(o);
        Candidate? best = null;
        if (_state.Settings.LogisticsEnabled && o.EconomicOpportunities is { } options &&
            o.Services is { } services && !services.OwnOrders.Any(s => s.Customer == Actor && s.Active))
        foreach (var q in options.ServiceQuotes)
        {
            var t = q.Terms;
            if (t.ContractId != 0 || t.PurchaseId != 0 || t.Destination != input.Id || t.ItemId != item ||
                t.Quantity > missing || q.FeeMinor > budget || q.Volume > FreeVolume(input)) continue;
            long trips = (q.Volume + bag.Capacity-1)/bag.Capacity;
            long time = TravelTicks(o,o.Participant.Position,q.SourcePosition) +
                (2*trips-1)*TravelTicks(o,q.SourcePosition,input.Position) + HandlingTicks(o,q.Volume)*2;
            long fee = (q.FeeMinor + t.Quantity-1)/t.Quantity;
            if (fee >= unit || q.FeeMinor >= time*_state.Settings.BaseWageMinor ||
                q.FeeMinor >= t.Quantity*BasePrice(o,item)) continue;
            best = One("PurchaseDelivery",item,1,new(ActionKind.RequestDeliveryService,VehicleId:t.VehicleId,
                Source:t.Source,Destination:t.Destination,ItemId:item,Quantity:t.Quantity,ServiceQuote:q.Token));
            unit = fee;
        }
        bool industrial = o.Economics?.EnterpriseSupply is { IndustrialPlanning:true,UseLegacyInvestment:false };
        if (o.OwnMarketBids.IsEmpty && (!industrial || _state.Settings.TradeEnabled))
        foreach (var lot in o.MarketOffers.Where(m => m.ItemId == item && m.Status == MarketOfferStatus.Collecting &&
            m.Seller != Actor && m.CreatedTick <= o.Tick && m.CutoffTick > o.Tick && CanTradeWith(o,m.Seller)))
        {
            long quantity = Math.Min(Math.Min(missing,lot.Quantity),Math.Min(FreeVolume(bag)/Volume(o,item),
                budget/Math.Max(1,lot.BasePriceMinor)));
            if (quantity == 0 || !Reachable(o,lot.Position)) continue;
            long time = TravelTicks(o,o.Participant.Position,lot.Position) + TravelTicks(o,lot.Position,input.Position)
                + o.Map.TradeWindowTicks + 2*HandlingTicks(o,quantity*Volume(o,item));
            long cost = lot.BasePriceMinor + time*_state.Settings.BaseWageMinor/quantity;
            if (cost >= unit || lot.BasePriceMinor > (industrial ? BuyLimit(o,item) : BasePrice(o,item))) continue;
            best = One("BuyInputs",item,1,new(ActionKind.SubmitBuyRequest,MarketOfferId:lot.Id,Quantity:quantity,
                MaximumPriceMinor:lot.BasePriceMinor));
            unit = cost;
        }
        return best;
    }

    internal static long ReturnRawForConstruction(long carried,long unit,long room,long reservedForProject) =>
        Math.Min(carried,Math.Max(0,room-reservedForProject)/unit);

    private Candidate? ExpandBusiness(ControllerObservation o,EnterpriseView e,RecipeDefinition recipe,
        ControllerInventory input,ControllerInventory output,long funds,out bool building)
    {
        building = false;
        var d = o.Development!;
        var b = o.Buildings.Single(x => x.Id.Value == e.Id.Value);
        var type = o.BuildingTypes.Single(t => t.Id == b.TypeId);
        bool industrial = o.Economics?.EnterpriseSupply is { IndustrialPlanning:true,UseLegacyInvestment:false };
        var current = type.Levels.Single(l => l.Level == e.Level);
        if (industrial && e.Installations.Length > 0) return null;
        bool install = industrial && type.WorkshopOutfit is not null && e.Workshops.Length < current.WorkshopSlots;
        var next = install
            ? current with { PriceMinor = type.WorkshopOutfit!.PriceMinor, Materials = type.WorkshopOutfit.Materials }
            : type.Levels.FirstOrDefault(l => l.Level == e.Level+1);
        long xp = d.Experience.Single(x => x.Industry == b.TypeId).Total;
        if (next is null || !install && !d.Rules.CanConstructLevel(b.TypeId,next.Level,xp))
        {
            if (_state.Business!.Goal == "Expansion") Goal(o,e,"",0,default,"LevelChanged");
            if (next is not null) ResearchObserver?.Invoke(new(o.Tick,Actor.Value,"NotGenerated","ExpandEnterprise",
                "IndustryExperience",Building:b.Id.Value,Actual:xp,Required:d.Rules.ExpansionThreshold(b.TypeId,next.Level)));
            return null;
        }
        var bag = Carrier(o);
        var market = o.ProductionContent!;
        bool preparing = d.Preparing.Contains(b.Id.Value);
        var costs = next.Materials;
        long owned(string item) => o.Inventories.Sum(i => Free(i,item)) + FreightDue(o,input.Id,item)
            + o.OwnDeliveryContracts.Where(c => c.Buyer == Actor && c.ItemId == item && c.ClosedTick is null).Sum(c => c.RemainingQuantity)
            + (industrial ? o.BuyOffers.Where(l => l.Buyer == Actor && l.Status == "Open" && l.DestinationInventory == input.Id &&
                l.ItemId == item).Sum(l => l.RemainingQuantity) : 0);
        long budget = next.PriceMinor;
        foreach (var m in costs)
        {
            long deficit = Math.Max(0,m.Quantity-owned(m.ItemId));
            if (deficit == 0 || m.ItemId == recipe.OutputItem) continue;
            var import = market.Rules.Imports.FirstOrDefault(i => i.ItemId == m.ItemId);
            if (import is null) return null;
            budget += deficit*import.UnitPriceMinor;
        }
        if (funds < budget)
        {
            building = true;
            Goal(o,e,"Expansion",budget,input.Position,"SaveForConstruction");
            if (preparing) return One("ResumeProduction","RebuildReserve",1,new(ActionKind.CancelExpansionPreparation,Building:b.Id));
            return null;
        }
        building = true;
        Goal(o,e,"Expansion",budget,input.Position,"StageMaterials");
        var system = o.OwnLogistics.FirstOrDefault(l => l.EnterpriseId == e.Id);
        if (system?.Queue.FirstOrDefault(j => j.Enabled && j.Destination == input.Id) is { } route)
            return One("ExpandEnterprise","DrainInbound",1,new(ActionKind.SetTransportRoute,Logistics:system.Id,
                Source:route.Source,Destination:route.Destination,ItemId:route.ItemId,Enabled:false));
        long volume = costs.Sum(m => Math.Max(0,m.Quantity-Free(input,m.ItemId))*Volume(o,m.ItemId));
        // Нельзя парковать занятую сырьём тележку у импорта, ожидая места под стройматериалы.
        // Сначала довозим сырьё, оставляя на входе место для всего проекта.
        if (industrial && volume > 0 && bag.OccupiedVolume > 0)
        {
            foreach (var part in recipe.Ingredients)
            {
                string raw = part.ItemId;
                if (costs.Any(m => m.ItemId == raw)) continue;
                long unload = ReturnRawForConstruction(Free(bag,raw),Volume(o,raw),FreeVolume(input),volume);
                if (unload > 0)
                    return At(o,input.Position,"SupplyProduction",raw,StockTransfer(bag,input,raw,unload).Action);
            }
        }
        // Остаток меньше партии уже не израсходуется сам. Когда весь комплект в наличии,
        // освобождаем место под последнюю доставку. Сырьё остаётся у владельца до запуска цеха.
        if (volume > FreeVolume(input) && costs.All(m => owned(m.ItemId) >= m.Quantity) &&
            recipe.Ingredients.Any(i => Free(input,i.ItemId) < i.Quantity))
        {
            foreach (var part in recipe.Ingredients)
            {
                string raw = part.ItemId;
                long excess = Free(input,raw) - costs.Where(m => m.ItemId == raw).Sum(m => m.Quantity);
                long size = Volume(o,raw);
                long take = Math.Min(excess,(volume-FreeVolume(input)+size-1)/size);
                long load = costs.Sum(m => Math.Max(0,m.Quantity-Free(input,m.ItemId)-Free(bag,m.ItemId))*Volume(o,m.ItemId));
                if (take > 0 && take*size + load <= FreeVolume(bag))
                    return At(o,input.Position,"ExpandEnterprise","MakeRoom:"+raw,StockTransfer(input,bag,raw,take).Action);
            }
        }
        if (industrial && _state.Settings.TradeEnabled && (o.Retail != null || _state.Settings.FutureContractsEnabled) &&
            o.TradingParticipants.Contains(Actor) && o.TradingParticipants.Length > 1)
        {
            // До покупки у терминала публикуем конечную заявку с доставкой.
            // Деньги резервирует Core. Открытая часть, договор и приёмка
            // последовательно заменяют друг друга в расчёте остатка.
            foreach (var m in costs)
            {
                if (m.ItemId == recipe.OutputItem || o.OwnMarketBids.Length > 0) continue;
                long missing = Math.Min(m.Quantity-owned(m.ItemId),FreeVolume(input)/Volume(o,m.ItemId));
                var import = market.Rules.Imports.FirstOrDefault(i => i.ItemId == m.ItemId);
                // После срыва местного договора на один срок поставки возвращаемся к импорту.
                if (missing <= 0 || import is null ||
                    o.OwnDeliveryContracts.Any(c => c.Buyer == Actor && c.DestinationInventory == input.Id &&
                        c.ItemId == m.ItemId && c.UnfulfilledQuantity > 0 && c.ClosedTick is { } closed &&
                        o.Tick-closed < o.DeliveryRules.ContractTtlTicks) ||
                    o.BuyOffers.Any(l => l.Buyer == Actor && l.ItemId == m.ItemId &&
                        (l.Status == "Open" || o.Tick-l.ExpiresAtTick < o.DeliveryRules.OfferTtlTicks))) continue;
                long price = Math.Min(import.UnitPriceMinor-1, BuyLimit(o,m.ItemId));
                if (price <= BasePrice(o,m.ItemId)) continue;
                // Нет оснований ждать все строительные товары разом.
                // Сначала интересует продукция стартовых цехов.
                if (!StartingSpecializations.StarterProduct(m.ItemId,o.Economics?.IndustrialOpening==true)) continue;
                if (o.Retail is { } retail)
                {
                    if (retail.Demand.Any(n => n.Buyer == Actor.Value && n.Item == m.ItemId)) continue;
                    return One("PublishNeed",m.ItemId,1,new(ActionKind.PublishNeed,ItemId:m.ItemId,Enabled:true,
                        Quantity:m.Quantity,MaximumPriceMinor:price,WageMinor:OperatingReserve(o)));
                }
                return One("PostInputOffer",m.ItemId,1,new(ActionKind.CreateBuyOffer,ItemId:m.ItemId,
                    Destination:input.Id,Quantity:missing,UnitPriceMinor:price));
            }
        }
        foreach (var m in costs.OrderByDescending(m => Free(bag,m.ItemId) > 0))
        {
            string item = m.ItemId;
            long deficit = m.Quantity-Free(input,item);
            if (deficit <= 0) continue;
            long room = FreeVolume(input)/Volume(o,item);
            long carried = Math.Min(Free(bag,item),Math.Min(deficit,room));
            if (carried > 0) return At(o,input.Position,"ExpandEnterprise","Unload:"+item,StockTransfer(bag,input,item,carried).Action);
            var source = o.Inventories.Where(i => i.Id != input.Id && i.Id != bag.Id && Free(i,item)>0)
                .OrderBy(i => Distance(o.Map,input.Position,i.Position)).ThenBy(i => i.Id.Value).FirstOrDefault();
            long limit = market.Rules.Imports.FirstOrDefault(x => x.ItemId == item)?.UnitPriceMinor ?? BasePrice(o,item);
            long procure = industrial ? m.Quantity-owned(item) : deficit-FreightDue(o,input.Id,item);
            if (item != recipe.OutputItem && Procure(o,input,item,procure,funds-budget,limit) is { } service)
                return service;
            if (source is not null)
            {
                long q = Math.Min(Math.Min(room,FreeVolume(bag)/Volume(o,item)),Math.Min(deficit,Free(source,item)));
                if (q <= 0) continue;
                var steps = new List<PlanStep>();
                Move(steps,o.Participant.Position,source.Position);
                steps.Add(StockTransfer(source,bag,item,q));
                Move(steps,source.Position,input.Position);
                steps.Add(StockTransfer(bag,input,item,q));
                return new("ExpandEnterprise","Stage:"+item,1,steps.ToArray());
            }
            if (item == recipe.OutputItem || o.OwnMarketBids.Any(bid => o.MarketOffers.Any(lot => lot.Id == bid.OfferId && lot.ItemId == item))) continue;
            var stock = market.Imports.FirstOrDefault(x => x.ItemId == item);
            if (stock is null) continue;
            long order = Math.Min(stock.Remaining,m.Quantity-owned(item));
            if (order > 0)
                return At(o,market.Terminal,"ExpandEnterprise","Import:"+item,new(ActionKind.BuyImport,ItemId:item,Quantity:order,
                    MaximumPriceMinor:o.Economics?.EnterpriseSupply?.CityPlanning == true ? limit : 0));
        }
        if (volume > 0 || system?.Trip is not null) return null;
        if (install)
        {
            Goal(o,e,"",0,default,"PaidWorkshop");
            return At(o,input.Position,"OutfitWorkshop",recipe.Id,new(ActionKind.OutfitWorkshop,Enterprise:e.Id));
        }
        if (!preparing && e.Workshops.Any(w => w.Enabled || w.BatchId != 0))
            return One("ExpandEnterprise","FinishBatches",1,new(ActionKind.PrepareEnterpriseExpansion,Building:b.Id));
        if (e.Workshops.Any(w => w.Enabled || w.BatchId != 0) || e.Installations.Length > 0) return null;
        return At(o,input.Position,"ExpandEnterprise","Build:"+next.Level,
            new(ActionKind.UpgradeBuilding,Building:b.Id,Quantity:next.Level));
    }
}
