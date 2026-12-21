using Simulation.Core;

namespace Agents.Algorithmic;

public sealed partial class AlgorithmicController
{
    // Ограничение исследовательского сценария. Действует только на следующем
    // выборе цели после завершения плана. Не меняет наблюдения и правила мира.
    internal sealed record ResearchInvestment(GameAction? Command = null,bool UseFleet = false,bool Expand = false);
    internal Func<ControllerObservation,ResearchInvestment?>? InvestmentStudy { get; set; }

    // Когда работа физически закончилась, пересматриваем только следующий шаг.
    // Бронь и количество ещё раз проверяет Core. Заявка на продажу выбирается по прибытии.
    private ControllerDecision RunEnterprise(ControllerObservation o, EnterpriseSupplyRules rules, bool completed)
    {
        if (_state.NextStep < _state.Plan.Length)
        {
            var a = _state.Plan[_state.NextStep].Action;
            if (a.Kind != ActionKind.Transfer || o.Inventories.Any(i => i.Id == a.Source && Free(i,a.ItemId) >= a.Quantity) &&
                o.Inventories.Any(i => i.Id == a.Destination && FreeVolume(i) >= a.Quantity * Volume(o,a.ItemId)))
                return new(_state.Goal,_state.Reason,[a],PlanStep:_state.NextStep);
            _state = _state with { Plan = [], NextStep = 0 };
        }
        if (!completed && o.Tick < _state.NextDecisionTick) return Wait("DecisionInterval");
        if (_state.Goal == "SupplyProduction" && _state.Plan.LastOrDefault()?.Action is
            { Kind: ActionKind.Transfer } leg && _state.Business is { } history && history.Departure > 0 &&
            Free(Carrier(o),leg.ItemId) == 0)
            _state = _state with { Business = history with { Trips = history.Trips + 1,
                OwnerTicks = history.OwnerTicks + o.Tick - history.Departure,
                Volume = history.Volume + leg.Quantity * Volume(o,leg.ItemId), Departure = 0 } };
        var research = InvestmentStudy?.Invoke(o);
        var plan = research?.Command is { } command
            ? One("InvestmentStudy",command.Kind.ToString(),1,command) : PlanEnterprise(o,rules,research);
        if (plan is null && rules.CityPlanning && !HasObligations(o))
            plan = ReuseShopMaterials(o);
        if (plan?.Goal == "SupplyProduction" && plan.Steps.Length > 1)
            _state = _state with { Business = (_state.Business ?? new()) with { Departure = o.Tick } };
        if (plan is null || plan.Goal == _state.BlockedGoal && o.Tick < _state.BlockedUntilTick)
            return Choose(o,[]);
        return Choose(o,[plan]);
    }

    // Участок мог купить другой предприниматель, пока мы везли материалы.
    // Сначала ищем свободную площадку, затем реальную заявку на излишек.
    private Candidate? ReuseShopMaterials(ControllerObservation o)
    {
        if (!_state.Settings.TradeEnabled || o.Enterprises.IsEmpty || o.TradingParticipants.Contains(Actor) ||
            o.Buildings.Any(b => b.Kind == BuildingKind.Shop) || o.Development?.Projects.Length > 0) return null;
        var bag = Carrier(o);
        if (bag.OccupiedVolume == 0) return null;
        foreach (var type in o.BuildingTypes.Where(t => t.Kind == BuildingKind.Shop && t.Footprint.Length == 1))
        {
            var level = type.Levels.Single(l => l.Level == 1);
            if (level.Materials.Length != 1) continue;
            var kit = level.Materials[0];
            if (Free(bag,kit.ItemId) < kit.Quantity || IsProductionInput(o,kit.ItemId) ||
                bag.OccupiedVolume != kit.Quantity * Volume(o,kit.ItemId)) continue;
            var plot = o.Plots.Where(p => (p.IsShopSite || p.ShopParticipantId == Actor) &&
                    p.BuildingId is null && (p.OwnerId is null || p.OwnerId == Actor) &&
                    (p.ReservedBy is null || p.ReservedBy == Actor) &&
                    o.Account.AvailableMinor - OperatingReserve(o) >= level.PriceMinor + (p.OwnerId is null ? p.PriceMinor : 0) &&
                    Reachable(o,p.Position))
                .OrderByDescending(p => p.OwnerId == Actor || p.ReservedBy == Actor)
                .ThenBy(p => Distance(o.Map,o.Participant.Position,p.Position)).ThenBy(p => p.Id.Value).FirstOrDefault();
            if (plot is not null)
            {
                var steps = new List<PlanStep>();
                Move(steps,o.Participant.Position,plot.Position);
                if (plot.OwnerId is null) steps.Add(new(new(ActionKind.BuyPlot,Plot:plot.Id)));
                steps.Add(new(new(ActionKind.Build,Target:plot.Position,BuildingTypeId:type.Id)));
                return new("BuildShop","ReuseCarriedMaterials",1,steps.ToArray());
            }
            if (BestOffer(o,kit.ItemId,kit.Quantity,o.Participant.Position) is { } offer)
                return At(o,offer.Position,"SellCarried","UnusedShopMaterials",new(ActionKind.SellAvailableToCapital,
                    ItemId:kit.ItemId,Quantity:Math.Min(kit.Quantity,offer.RemainingQuantity),OfferId:offer.Id));
        }
        return null;
    }

    private static Candidate At(ControllerObservation o, Cell location, string goal, string reason, GameAction command)
    {
        var steps = new List<PlanStep>();
        if (o.Retail == null || command.Kind is not (ActionKind.BuyHandcart or ActionKind.BuyImport or ActionKind.BuyVehicle))
            Move(steps,o.Participant.Position,location);
        steps.Add(new(command));
        return new(goal,reason,1,steps.ToArray());
    }

    private Candidate? PlanEnterprise(ControllerObservation o, EnterpriseSupplyRules rules, ResearchInvestment? research = null)
    {
        var bag = Carrier(o);
        var direction = StartingSpecializations.ForProgram(o.Economics!.StartingIndustry)!;
        var recipe = o.Map.Recipes.First(r => r.Id == direction.RecipeId);
        long reserve = OperatingReserve(o);
        long funds = o.Account.AvailableMinor - reserve;
        if (o.ProvincialProgram is { Status:"Offered" } or { SupplyCollected:false })
            return DevelopmentCandidates(o).FirstOrDefault();

        if (rules.CartEnabled && o.Economics.Handcart is null && o.Fleet is { } dealer && funds >= rules.CartPriceMinor)
        {
            long input = recipe.Ingredients.Sum(i => i.Quantity * Volume(o,i.ItemId));
            long output = recipe.OutputQuantity * Volume(o,recipe.OutputItem);
            // Для повторяющегося подвоза мелкая партия может целиком войти
            // в рюкзак, а запас на несколько смен потребует нескольких походов.
            long batches = o.Economics.Workshops?.CyclePercent is null ? 1 : rules.StartBatches;
            long Trips(long cap) => (input*batches+cap-1)/cap + (output*batches+cap-1)/cap;
            long saved = Trips(bag.Capacity)-Trips(rules.CartCapacity);
            long margin = recipe.OutputQuantity * BasePrice(o,recipe.OutputItem) - recipe.EnergyPerBatchMinor -
                WorkshopRules.Payroll(o.Economics.Workshops, _state.Settings.BaseWageMinor, recipe.FullStaffTicks * recipe.RequiredStaff);
            bool repays = o.Economics.Workshops?.CyclePercent is null || saved * margin *
                (rules.InvestmentHorizonTicks ?? 24000) / (batches * recipe.FullStaffTicks * Trips(bag.Capacity)) > rules.CartPriceMinor;
            if (saved > 0 && margin > 0 && repays && Reachable(o,dealer.Dealer))
                return At(o,dealer.Dealer,"BuyHandcart","FewerTrips",new(ActionKind.BuyHandcart));
        }

        if (o.Development!.Projects.Length > 0) return null;
        if (o.Enterprises.Length == 0) return DevelopmentCandidates(o).FirstOrDefault();
        var e = o.Enterprises[0];
        if(o.Economics.Industry is {} policy)
        {
            var primary=o.Enterprises.FirstOrDefault(x=>o.Buildings.Any(b=>b.Id.Value==x.Id.Value&&b.TypeId==direction.IndustryId));
            if(primary==null)return DevelopmentCandidates(o,direction.IndustryId).FirstOrDefault(c=>c.Goal=="BuildProduction");
            e=primary;
            if(Portfolio(o,e,funds,policy) is {} plan)return plan;
        }
        if(Automates(o)&&rules.Invest&&rules.Mechanization&&research==null&&_state.Business!=null&&
            !o.Development.Preparing.Contains(e.Id.Value)&&e.RecipeId==recipe.Id&&
            (o.Equipment.Any(m=>m.ReasonCode=="NoOutputSpace")||o.Fleet?.Vehicles.Any(v=>
                v.Model.EquipmentTypeId==null&&!v.Model.MaterialsOnly&&v.Logistics.Value==0)==true)&&
            PlanMachinery(o,e,recipe,Inventory(o,e.InputId),funds,o.CapitalOffers.Where(x=>x.ItemId==recipe.OutputItem)
                .Sum(x=>x.RemainingQuantity),true) is {} haul)return haul;
        if (o.Retail is { } retail && _state.Settings.TradeEnabled && RetailHaul(o,e,retail) is { } shipment)
            return shipment;
        var store = Inventory(o,e.InputId);
        var finished = Inventory(o,e.OutputId);
        if (rules.CityPlanning && recipe.Id == "mill_flour" && !HasObligations(o) &&
            !o.Development.Preparing.Contains(e.Id.Value))
        {
            if (Bakery(o,e,store,finished,funds) is { } bakery) return bakery;
            if (e.RecipeId == "bake_bread" && (e.BatchId != 0 ||
                e.Enabled && Free(store,"flour") >= o.Map.Recipes.Single(r => r.Id == e.RecipeId).Ingredients[0].Quantity &&
                e.ReasonCode != "NoMoney")) return null;
        }
        if (e.RecipeId != recipe.Id && e.BatchId == 0)
            return e.Enabled ? One("SwitchLine",recipe.Id,1,new(ActionKind.SetProductionEnabled,Enterprise:e.Id,Enabled:false))
                : One("SelectRecipe",recipe.Id,1,new(ActionKind.SetRecipe,Enterprise:e.Id,RecipeId:recipe.Id));

        var content = o.ProductionContent!;
        string product = recipe.OutputItem;
        if (rules is { IndustrialPlanning:true,UseLegacyInvestment:false } && HasObligations(o))
            return Restock(o,rules,e,recipe,store,finished,
                o.CapitalOffers.Where(x => x.ItemId == product).Sum(x => x.RemainingQuantity),Math.Max(0,funds));
        long sale = Free(bag,product);
        var orders = o.CapitalOffers.Where(x => x.ItemId == product && x.RemainingQuantity > 0 &&
            (x.ExpiresAtTick is null || x.ExpiresAtTick > o.Tick)).OrderByDescending(x => x.UnitPriceMinor).ThenBy(x => x.Id).ToArray();
        var city = rules.CityPlanning ? CityBid(o,product) : null;
        long demand = orders.Sum(x => x.RemainingQuantity) + (city?.Quantity ?? 0);
        if (sale > 0)
        {
            if (city is not null && city.UnitPriceMinor >= (orders.FirstOrDefault()?.UnitPriceMinor ?? 0))
                return At(o,content.Terminal,"SellCityGoods",product,SellToCity(city,sale));
            if (orders.FirstOrDefault() is { } offer)
                return At(o,offer.Position,"SellCarried",product,new(ActionKind.SellAvailableToCapital,
                    ItemId:product,Quantity:Math.Min(offer.RemainingQuantity,sale),OfferId:offer.Id));
            if (o.ProvincialProgram!.NextStep == "sell" && sale >= recipe.OutputQuantity)
                return At(o,content.Terminal,"SellProvincialOutput",product,new(ActionKind.SellProvincialOutput,
                    ItemId:product,Quantity:recipe.OutputQuantity));
            if (FreeVolume(finished) >= sale * Volume(o,product) && o.Participant.Position != content.Terminal)
                return At(o,store.Position,"ReturnUnsold",product,StockTransfer(bag,finished,product,sale).Action);
            return null;
        }
        bool industrial = rules.IndustrialPlanning && !rules.UseLegacyInvestment;
        bool building = false;
        if (industrial && !o.Development.Preparing.Contains(e.Id.Value))
        {
            // После реконструкции возобновляем каждую оплаченную линию отдельно.
            var paused = e.Workshops.FirstOrDefault(w => !w.Enabled && w.RecipeId == recipe.Id);
            if (paused is not null && funds > 0 && ProductionWorthRunning(o,e,paused.GroupId))
                return One("ResumeProduction",recipe.Id,1,new(ActionKind.SetProductionEnabled,
                    Enterprise:e.Id,WorkshopId:paused.Id,Enabled:true));
            if (o.Economics.Workshops?.CyclePercent is not null && funds > 0 && demand > 0 &&
                _state.Settings.LogisticsEnabled && o.OwnLogistics.FirstOrDefault(l => l.EnterpriseId == e.Id) is { } system &&
                !Automates(o) && ExtractionRoute(o,system,e,store,recipe) is { } supply) return supply;
            if (o.Unemployed < recipe.RequiredStaff && o.Participant.Position == store.Position &&
                e.Enabled && e.Staff < recipe.RequiredStaff && WageCandidates(o).FirstOrDefault() is { } wage)
                return wage;
        }
        if (rules.Invest && _state.Settings.ExpansionWeight > 0 && _state.Business is not null)
        {
            bool staging = industrial && (o.Development.Preparing.Contains(e.Id.Value) ||
                _state.Business.Goal == "Expansion" && _state.Business.Level == e.Level && funds >= _state.Business.Saving);
            if (industrial && !staging && rules.Mechanization && research?.UseFleet != false &&
                PlanMachinery(o,e,recipe,store,funds,demand,research is null) is { } machine)
                return machine;
            if (research is null && industrial && !staging && TradingAccess(o,e,recipe,funds) is { } shop) return shop;
            if (research?.Expand ?? (!industrial || staging || MoreCapacityUseful(o,e,recipe,store,finished,demand)))
            {
                var expansion = ExpandBusiness(o,e,recipe,store,finished,funds,out building);
                if (expansion is not null) return expansion;
            }
            if (!industrial && rules.Mechanization && !building && Mechanize(o,e,recipe,store,funds,demand) is { } investment)
                return investment;
        }
        if (o.Economics.Handcart is { Attached:false } cart && bag.OccupiedVolume == 0 &&
            o.Fleet!.Vehicles.All(v => v.Vehicle.Driver != Actor.Value))
            return At(o,cart.Position,"CollectHandcart","ResumeHaul",new(ActionKind.AttachHandcart));
        if (!industrial && !e.Enabled && !o.Development.Preparing.Contains(e.Id.Value) && o.Account.AvailableMinor > 0)
            return One("ResumeProduction",recipe.Id,1,new(ActionKind.SetProductionEnabled,Enterprise:e.Id,Enabled:true));

        long held = Free(finished,product);
        long take = Math.Min(held,FreeVolume(bag)/Volume(o,product));
        long available = Routed(o,e.OutputId,product,true) && funds>0 ? 0 : Math.Min(take,demand);
        if (demand == 0 && o.ProvincialProgram!.NextStep == "sell" && take >= recipe.OutputQuantity)
            available = recipe.OutputQuantity;
        bool full = take > 0 && take == FreeVolume(bag)/Volume(o,product);
        bool needed = funds < 0 || FreeVolume(finished) < recipe.OutputQuantity * Volume(o,product);
        bool keepMaterial = product == "plank" || rules.CityPlanning && product == "gravel";
        if (building && keepMaterial && !needed && funds >= _state.Business!.Saving) available = 0;
        if (industrial && !building && o.Development.Preparing.Contains(e.Id.Value)) return null;
        bool committed = building && funds >= _state.Business!.Saving;
        if (o.Retail is null && industrial && !committed && !o.OwnSupplyRequests.Any() &&
            !o.OwnDeliveryContracts.Any(c => c.Supplier == Actor && c.ClosedTick is null) &&
            (city is null || city.UnitPriceMinor < (orders.FirstOrDefault()?.UnitPriceMinor ?? 0) ||
             city.Quantity < Math.Min(held,recipe.OutputQuantity)) &&
            DispatchOrder(o,e,recipe,finished,orders,funds) is { } order) return order;
        if (rules.IndustrialPlanning && rules.Replenish && !committed && !needed && !full && available > 0 &&
            e.CompletedBatches > 1 && demand > held &&
            Restock(o,rules,e,recipe,store,finished,demand,Math.Max(0,funds)) is { } priority) return priority;
        if (rules.CityPlanning && !committed && !needed && SupplyNeighbour(o,e,recipe,funds) is { } neighbour)
            return neighbour;
        if (available > 0 && (needed || full || held >= recipe.OutputQuantity || rules.IndustrialPlanning))
        {
            var steps = new List<PlanStep>();
            Move(steps,o.Participant.Position,finished.Position);
            steps.Add(StockTransfer(finished,bag,product,available));
            Move(steps,finished.Position,content.Terminal);
            return new("SellOutput",product,1,steps.ToArray());
        }
        if (industrial && committed && !keepMaterial)
        {
            // Резерв для оплаченной доставки уже вычтен из свободного места.
            // Пока ждём поставщика, работающую линию можно снабжать на остаток денег.
            if (o.Development.Preparing.Contains(e.Id.Value) || !o.OwnDeliveryContracts.Any(c =>
                c.Buyer == Actor && c.DestinationInventory == store.Id && c.ClosedTick is null)) return null;
            funds -= _state.Business!.Saving;
        }
        return Restock(o,rules,e,recipe,store,finished,demand,Math.Max(0,funds));
    }

    internal static long SupplyTarget(long capacityBatches,long delay,long cycle,long parallel,long funded,long cashBatches,
        long spaceBatches,bool proactive)
    {
        long buffer = proactive ? Math.Clamp(1 + delay * parallel / Math.Max(1,cycle),3,5) : 1;
        return Math.Min(capacityBatches,Math.Min(spaceBatches,Math.Min(Math.Max(1,cashBatches),Math.Min(buffer,Math.Max(1,funded)))));
    }

    private Candidate? Restock(ControllerObservation o,EnterpriseSupplyRules rules,EnterpriseView e,RecipeDefinition recipe,
        ControllerInventory input,ControllerInventory output,long demand,long funds)
    {
        var bag = Carrier(o);
        long cycle = recipe.FullStaffTicks * recipe.RequiredStaff / Math.Max(1,e.Staff);
        long staff = Math.Max(1,e.Workshops.Count(u => u.Enabled && u.RecipeId == recipe.Id));
        long batchVolume = recipe.Ingredients.Sum(i => i.Quantity*Volume(o,i.ItemId));
        long cost = recipe.EnergyPerBatchMinor + WorkshopRules.Payroll(o.Economics?.Workshops, _state.Settings.BaseWageMinor, recipe.FullStaffTicks * recipe.RequiredStaff);
        long room = FreeVolume(output)/(recipe.OutputQuantity*Volume(o,recipe.OutputItem));
        long sales = Math.Max(0,demand-Free(output,recipe.OutputItem))/recipe.OutputQuantity;
        if (rules.IndustrialPlanning)
        {
            var group = o.EmploymentGroups.Single(g => g.Id.Value == e.Id.Value);
            int people = Math.Clamp(e.Staff, recipe.MinimumStaff, recipe.RequiredStaff);
            long speed = Math.Max(1,o.Economics!.Workshops!.Productivity(people,recipe));
            cycle = (100 * recipe.FullStaffTicks + speed - 1) / speed;
            cost = WorkshopRules.Payroll(o.Economics.Workshops, Math.Max(group.WageMinor,group.PendingWageMinor ?? group.WageMinor), cycle * people) +
                recipe.EnergyPerBatchMinor;
            // Последнюю частично востребованную партию тоже можно продать.
            sales = (Math.Max(0,demand-Free(output,recipe.OutputItem)) + recipe.OutputQuantity - 1)/recipe.OutputQuantity;
        }
        long Incoming(string item) => FreightDue(o,input.Id,item) + o.OwnDeliveryContracts.Where(c => c.Buyer == Actor && c.ClosedTick is null && c.ItemId == item)
            .Sum(c => c.RemainingQuantity) + o.OwnMarketAllocations.Where(c => c.ItemId == item && c.Buyer == Actor).Sum(c => c.RemainingQuantity);
        foreach (var part in recipe.Ingredients.OrderBy(i => (Free(input,i.ItemId)+Incoming(i.ItemId))*100/i.Quantity))
        {
            string item = part.ItemId;
            long space = InputSpace(o,input,recipe,item);
            long carried = Math.Min(space,Free(bag,item));
            if (carried > 0) return At(o,input.Position,"SupplyProduction",item,StockTransfer(bag,input,item,carried).Action);
            if(Routed(o,input.Id,item,false) && (Incoming(item)>0 || Free(input,item)>=part.Quantity ||
                o.Equipment.Any(m=>Free(Inventory(o,m.StorageId),item)>0)))continue;
            long limit = Math.Min(space,FreeVolume(bag)/Volume(o,item));
            if (limit == 0) continue;
            var sites = o.Resources.Where(r => r.ItemId == item && r.Stock > r.Reserved &&
                ResourceRightsRules.Manual(Open(o),r.Public,r.Owner?.Value,r.Tenant?.Value,r.LeaseUntil,Actor.Value,o.Tick))
                .Select(r => (Site:r, Distance:Distance(o.Map,input.Position,r.Position)))
                .Where(x => x.Distance >= 0).OrderBy(x => x.Distance).Take(4).ToArray();
            long delay = sites.Length == 0 ? cycle : 2*TravelTicks(o,input.Position,sites[0].Site.Position)
                + Math.Min(part.Quantity,limit)*o.Map.HarvestTicksPerUnit;
            if (rules.IndustrialPlanning)
                delay += HandlingTicks(o,Math.Min(limit,part.Quantity)*Volume(o,item)) + _state.Settings.DecisionIntervalTicks;
            long target = part.Quantity*SupplyTarget(input.Capacity/batchVolume,delay,cycle,staff,sales,
                funds/Math.Max(1,cost),room,rules.Replenish);
            if (rules is { CityPlanning:true, Replenish:true, Continuous: { } limitRules })
            {
                long preferred = CityBuffer(limitRules,delay,cycle,staff);
                long roomAndCash = Math.Min(room,Math.Max(1,funds/Math.Max(1,cost)));
                target = part.Quantity*Math.Min(input.Capacity/batchVolume,
                    Math.Min(preferred,Math.Min(roomAndCash,Math.Max(1,sales))));
            }
            long pending = Incoming(item);
            long missing = target-Free(input,item)-pending;
            ResearchObserver?.Invoke(new(o.Tick,Actor.Value,"Stock","SupplyProduction",item,Building:e.Id.Value,
                Actual:Free(input,item)+pending,Required:target));
            if (missing <= 0) continue;
            if (rules.IndustrialPlanning)
            {
                // Машина уже движется. Владелец поедет только при дефиците после приёмки.
                if (pending > 0 && pending + Free(input,item) >= part.Quantity*staff) continue;
                if (missing < Math.Min(limit,part.Quantity) && Free(input,item) >= part.Quantity*staff) continue;
            }
            if (o.Economics?.Workshops?.CyclePercent is not null && o.OwnLogistics.Any(l =>
                l.InboundEnabled && l.Trip is null && l.ReasonCode is "GroupingCargo" or "Ready" &&
                l.Queue.Any(j => j.Enabled && j.Destination == input.Id && j.ItemId == item &&
                    Free(Inventory(o,j.Source),item) >= part.Quantity))) continue;
            long q = Math.Min(limit,missing);
            Candidate? best = null;
            long unit = long.MaxValue;
            void Compare(Cell from,ControllerInventory? source,long load,long price)
            {
                if (load <= 0) return;
                long ticks = TravelTicks(o,o.Participant.Position,from) + TravelTicks(o,from,input.Position)
                    + HandlingTicks(o,load*Volume(o,item)) + (source is null ? load*o.Map.HarvestTicksPerUnit : HandlingTicks(o,load*Volume(o,item)));
                long rate = price + ticks*_state.Settings.BaseWageMinor/load;
                if (rules.IndustrialPlanning && source is not null &&
                    o.OwnLogistics.Any(l => l.InboundEnabled && l.Queue.Any(j => j.Enabled &&
                        j.Source == source.Id && j.Destination == input.Id && j.ItemId == item)) &&
                    (pending > 0 || Free(input,item) >= part.Quantity*staff)) return;
                if (rate >= unit) return;
                var steps = new List<PlanStep>();
                Move(steps,o.Participant.Position,from);
                steps.Add(source is null ? new(new(ActionKind.Harvest,ItemId:item,Quantity:load)) : StockTransfer(source,bag,item,load));
                Move(steps,from,input.Position);
                steps.Add(StockTransfer(bag,input,item,load));
                best = new("SupplyProduction",(source is null ? "Harvest:" : "Stock:")+item,1,steps.ToArray());
                unit = rate;
            }
            foreach (var bin in o.Inventories.Where(i => i.Id != input.Id && i.Id != bag.Id && Free(i,item) > 0 &&
                PersonalSupplyStore(o,i.Id) && Reachable(o,i.Position) && Distance(o.Map,i.Position,input.Position) >= 0))
                Compare(bin.Position,bin,Math.Min(q,Free(bin,item)),0);
            foreach (var (site,_) in sites) Compare(site.Position,null,Math.Min(q,site.Stock-site.Reserved),0);
            if (rules is { CityPlanning:true, Replenish:true, Continuous: { } supply } &&
                LocalStandingOrder(o,e,recipe,unit,cost,demand,funds,supply) is { } standing) return standing;
            if (Procure(o,input,item,missing,funds,unit) is { } paid) return paid;
            if (best is not null) return best;
        }
        return null;
    }
}
