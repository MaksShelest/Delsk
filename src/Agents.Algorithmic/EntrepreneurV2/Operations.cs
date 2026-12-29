using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Execution;

namespace Agents.Algorithmic;

internal static class Operations
{
    internal static void Generate(Business b, Options options)
    {
        if (b.Portfolio?.ReviewMobility==true && b.O.Fleet?.Vehicles.FirstOrDefault(v=>
            v.Vehicle.Driver==b.Actor && v.Model.EquipmentTypeId==null) is {} parked)
        {
            options.Add(null,"LeaveTruck","InterruptedTravel",parked.Model.Id,1,0,1,0,1,0,
                [new(ActionKind.LeaveVehicle,VehicleId:parked.Vehicle.Id)]);
            return;
        }
        if(b.Stage>=4)ChainPlanning.Recovery(b,options);
        if (b.Memory.Enterprise!=null) Provision.Collect(b,options);
        if (b.Lines.Length==0) { Start(b,options); return; }
        var o=b.O;
        // При отменённом переезде сначала освободить владельца от управления техникой.
        if (o.Fleet?.Vehicles.FirstOrDefault(v=>v.Vehicle.Driver==b.Actor && v.Model.EquipmentTypeId!=null) is {} driven &&
            b.Memory.Failures.Any(f=>f.Key.StartsWith("deploy:",StringComparison.Ordinal) && f.Until>b.Tick))
        {
            options.Add(null,"LeaveMachine","InterruptedTravel",driven.Model.Id,1,0,
                Math.Max(1,b.Settings.BaseWageMinor),0,1,0,[new(ActionKind.LeaveVehicle,VehicleId:driven.Vehicle.Id)]);
            return;
        }
        if (b.Plan!=null)
        {
            b.Industry?.Execute(b,options);
            Circuit.Review(b,options);
            if (b.Living is {} living) LivingStrategy.Review(b,options,living);
            else IndustrialPortfolio.Develop(b,options);
            if (b.Coordinated) IndustrialPortfolio.Coordinate(b,options);
        }
        if(b.Stage>=4 && b.Settings.TradeEnabled)ChainPlanning.Review(b,options);
        if (b.Stage>0 && b.Settings.TradeEnabled) LocalTrade.Review(b,options);
        if (b.Memory.Trade!=null)
        {
            InventoryPolicy.Review(b);
            Replenishment.Generate(b,options);
        }
        if (b.Memory.Market!=null) ShopPolicy.Review(b,options);
        if (b.Memory.Enterprise!=null) Assortment.Generate(b,options);
        foreach (var l in b.Lines)
        {
            if (b.Industry?.Focus?.Plant!=l.Id) Recipes.Compare(b,options,l);
            if (l==b.Lines.First(x=>x.Id==l.Id && x.Product==l.Product))
                Supply.Consumables(b,options,l);
            bool surplus=GrowthMemory.Surplus(b,l);
            if (surplus && l.Workshop.Enabled && !l.InProcess)
                options.Add(l,"HoldOutput","Surplus",l.Product,l.Recipe.OutputQuantity,l.Held,
                    Math.Max(1,l.BatchCost),0,1,0,
                    [new(ActionKind.SetProductionEnabled,Enterprise:l.Plant.Id,WorkshopId:l.Workshop.Id,Enabled:false)]);
            if (!surplus && (b.Industry?.Focus is not {} choice || choice.Plant!=l.Id ||
                choice.Recipe==l.Recipe.Id && !GrowthMemory.Pausing(b,l))) Supply.Materials(b,options,l);
            Staff(b,options,l);
            if (!l.Workshop.Enabled && (!surplus || l.InProcess) && !GrowthMemory.Pausing(b,l) && o.Development?.Projects.Any(p=>p.BuildingId==l.Id)!=true && !b.Preparing(l) && !l.Full && (l.Margin>0 || l.InProcess) && b.Cash>=l.BatchCost)
                options.Add(l,"ResumeProduction",l.Blocker,l.Product,1,0,Math.Max(1,l.Margin),0,1,0,
                    [new(ActionKind.SetProductionEnabled,Enterprise:l.Plant.Id,
                        WorkshopId:l.Plant.Workshops.IsDefaultOrEmpty ? 0 : l.Workshop.Id,Enabled:true)]);
            if (l.Plant.Installations.IsDefaultOrEmpty && b.Preparing(l) && b.Lines.All(x=>x.Id!=l.Id || !x.InProcess) &&
                !GrowthMemory.Pausing(b,l) && b.Memory.Proposals.All(p=>p.Plant!=l.Id || p.Goal!="ExpandEnterprise") && o.Development!.Projects.All(p=>p.BuildingId!=l.Id))
                options.Add(l,"CancelExpansion","RestoreCapacity",l.Product,1,0,Math.Max(1,l.Margin),0,1,0,
                    [new(ActionKind.CancelExpansionPreparation,Building:new(l.Id))]);
        }
        foreach (var l in b.Lines.DistinctBy(l=>l.Id))
        {
            foreach (var item in l.Output.Stock.Where(s=>s.Quantity>s.Reserved).Select(s=>s.ItemId)
                         .Concat(b.Bag.Stock.Select(s=>s.ItemId).Where(i=>o.Map.Recipes.Any(r=>r.OutputItem==i)))
                         .Append(l.Product).Distinct())
                if (b.Plan?.Component!=item && !(b.Industry?.Technology is {} t && t.Plant==l.Id &&
                    item is "motor" or "chip" && l.Plant.Level<=2)) Sales.Generate(b,options,l,item);
            Assets.Operate(b,options,l);
        }
        foreach (var proposal in b.Memory.Proposals) Assets.Invest(b,options,proposal);
        if (o.Economics?.Handcart is {Attached:false} cart && (!o.Equipment.Any(m=>m.Deployed==false) ||
            b.Portfolio?.ReviewMobility==true && cart.Position==o.Participant.Position && !options.Candidates.Any(x=>x.Goal=="Deploy")))
            options.Add(null,"CollectHandcart","FreeCapacity","",1,0,b.Lines.Max(l=>l.Margin),0,b.Travel(o.Participant.Position,cart.Position),0,
                At(o.Participant.Position,cart.Position,new(ActionKind.AttachHandcart)));
        if (b.Bag.OccupiedVolume>0 && (b.Bag.OccupiedVolume*2>=b.Bag.Capacity ||
            o.Equipment.Any(m=>m.Deployed==false) || b.Lines.Any(x=>x.Full || b.Preparing(x)) ||
            b.Bag.Stock.Any(s=>b.Lines.Any(x=>x.Recipe.Uses(s.ItemId)))))
            Stow(b,options);
        YieldAccess(b,options);
    }

    private static void Start(Business b, Options options)
    {
        var o=b.O;
        var here=o.Participant.Position;
        if (o.ProvincialProgram is {Status:"Offered"} p)
        {
            options.Add(null,"AcceptProvincialSupport","FundedStart",p.IndustryId,1,0,p.SupplyValueMinor+p.ParcelRemaining,0,1,0,
                [new(ActionKind.AcceptProvincialSupport)]);
            return;
        }
        if (o.ProvincialProgram is {Status:"Open",SupplyCollected:false} open && o.ProductionContent is {} market)
        {
            options.Add(null,"CollectProvincialSupply","ConstructionMaterials",open.IndustryId,1,0,open.SupplyValueMinor,0,
                b.Travel(here,market.Terminal),0,At(here,market.Terminal,new(ActionKind.CollectProvincialSupply)));
            return;
        }
        if (o.Development is not { Projects.Length:0 }) return;
        var industry=o.Economics?.StartingIndustry ?? o.ProvincialProgram?.IndustryId;
        if (o.Economics?.EnterpriseSupply is { CartEnabled:true } rules && o.Fleet is {} fleet && b.Settings.LogisticsEnabled)
        {
            if (o.Economics.Handcart is {Attached:false} cart)
            {
                options.Add(null,"CollectHandcart","ConstructionHaul","",1,0,rules.CartPriceMinor,0,b.Travel(here,cart.Position),0,
                    At(here,cart.Position,new(ActionKind.AttachHandcart)));
                return;
            }
            if (o.Economics.Handcart==null && b.Cash>=b.Reserve+rules.CartPriceMinor &&
                StartingSpecializations.ForProgram(industry) is {} dir)
            {
                var r=o.Map.Recipes.First(x=>x.Id==dir.RecipeId);
                long volume=rules.StartBatches*(r.Ingredients.Sum(i=>i.Quantity*b.Volume(i.ItemId))+r.OutputQuantity*b.Volume(r.OutputItem));
                long trips=(volume-1)/b.Bag.Capacity-(volume-1)/rules.CartCapacity;
                long savings=trips*b.Settings.BaseWageMinor*Math.Max(1,b.Travel(here,fleet.Dealer))*Math.Min(60,(rules.InvestmentHorizonTicks ?? 24000)/600);
                if (savings>rules.CartPriceMinor && !b.Memory.Avoid("cart",b.Tick))
                {
                    options.Add(null,"BuyHandcart","RepeatedHaul",r.OutputItem,volume,b.Bag.Capacity,savings,rules.CartPriceMinor,1,0,
                        o.Retail==null ? At(here,fleet.Dealer,new(ActionKind.BuyHandcart)) : [new(ActionKind.BuyHandcart)],"cart");
                    return;
                }
            }
        }
        // Общий построитель команд участка, доставки материалов и стройки. Оценка V1 не используется.
        var build=Builder(b).DevelopmentCandidates(o,industry,b).FirstOrDefault(c=>c.Goal=="BuildProduction");
        if (build!=null)
            options.Add(null,build.Goal,build.Reason,industry ?? b.Settings.PreferredInput,1,0,
                Math.Max(1,o.ProvincialProgram?.ConstructionRemaining ?? b.Cash),0,build.Steps.Length,0,
                [..build.Steps.Select(s=>s.Action)]);
    }

    internal static AlgorithmicController Builder(Business b) => new(b.Settings with
        { ProductionPolicy=null, CoherentEconomy=true, ExpansionWeight=100 },0,[]);

    private static void Staff(Business b, Options options,Line l)
    {
        if (l.Group is not {} g || g.PendingWageMinor!=null || b.Tick<b.Memory.WageReview ||
            l.Workshop.Staff>=l.Recipe.RequiredStaff || l.Full || b.Preparing(l)) return;
        bool shortStaff=l.Workshop.Staff<l.Recipe.MinimumStaff;
        // Найм возобновляется только после подвоза. Не повышаем ставку при каждом открытии вакансии.
        if (l.Blocker=="NoBoxes" || g.WageMinor>0 && (!shortStaff || l.Stalled<b.Settings.WageReviewTicks ||
            !g.Ready || b.O.Unemployed>0 && g.TargetHeadcount>=l.Recipe.MinimumStaff)) return;
        if (g.WageMinor>0 && !l.InProcess && l.Recipe.Ingredients.Any(i=>Free(l.Input,i.ItemId)<i.Quantity)) return;
        var donor=b.Lines.FirstOrDefault(x=>x.Id==l.Id && x.Workshop.Staff>x.Recipe.MinimumStaff && x.Workshop.Id!=l.Workshop.Id);
        if (shortStaff && donor!=null)
            options.Add(l,"AssignWorkers","ShortCrew",l.Product,l.Recipe.MinimumStaff,l.Workshop.Staff,l.Margin,0,1,5,
                [new(ActionKind.AssignWorkshopWorkers,Enterprise:l.Plant.Id,WorkshopId:l.Workshop.Id,Group:donor.Workshop.GroupId,Quantity:1)]);
        long wage=Math.Min(b.Settings.MaximumWageMinor,Math.Max(b.Settings.BaseWageMinor,g.WageMinor+b.Settings.WageRaiseMinor));
        long cost=b.Expense(l.Recipe,wage,l.Plant.Level,l.Price);
        if (wage<=g.WageMinor || cost>=l.Price*l.Recipe.OutputQuantity || b.Cash<cost) return;
        options.Add(l,"AdjustWage","ShortCrew",l.Product,l.Recipe.RequiredStaff,l.Workshop.Staff,l.Price*l.Recipe.OutputQuantity,
            cost,b.Travel(b.O.Participant.Position,l.Input.Position),10,
            At(b.O.Participant.Position,l.Input.Position,new(ActionKind.SetWage,Group:g.Id,WageMinor:wage)));
    }

    // Отойти от занятой точки, если владелец не занят своей погрузкой.
    // Нельзя из наблюдения считать чужие будущие перемещения.
    internal static void YieldAccess(Business b,Options options)
    {
        var o=b.O;
        var here=o.Participant.Position;
        if (o.Map.NonBlockingTraffic || o.Fleet==null || o.Fleet.Vehicles.Any(v=>v.Vehicle.Driver==b.Actor)) return;
        bool terminal=here==o.ProductionContent?.Terminal;
        bool berth=o.Retail?.Routes.Any(r=>!r.Paused && r.Started>0 &&
            r.Plan.Stops[r.Stop].Actions.Any(a=>a.Inventory!=0 &&
                o.Inventories.Any(i=>i.Id.Value==a.Inventory && i.Position==here)))==true;
        if (!berth && !terminal) return;
        foreach (var target in new[]{new Cell(here.X,here.Z+1),new Cell(here.X,here.Z-1),
                     new Cell(here.X+1,here.Z),new Cell(here.X-1,here.Z)}
                 .OrderBy(c=>o.Roads?.Cells.Any(r=>r.Cell==c)==true))
        {
            if (target.X<0 || target.Z<0 || target.X>=o.Map.Width || target.Z>=o.Map.Height ||
                o.Map.BlockedCells.Contains(target) || o.Fleet.Vehicles.Any(v=>v.Position==target) ||
                b.Memory.Avoid(Options.PathKey(target),b.Tick)) continue;
            options.Add(null,"YieldAccess",berth?"Unloading":"Terminal","",1,0,
                berth?b.Settings.BaseWageMinor*b.CrisisTicks:1,0,1,0,[new(ActionKind.MoveTo,Target:target)],
                "yield:"+Options.PathKey(target));
            return;
        }
    }

    internal static void Stow(Business b,Options options)
    {
        foreach (var part in b.Bag.Stock.Where(s=>s.Quantity>s.Reserved))
        {
            var l=b.Lines.FirstOrDefault(x=>x.Recipe.Uses(part.ItemId)) ?? b.Lines.MinBy(x=>b.Travel(b.O.Participant.Position,x.Input.Position))!;
            if (b.Memory.Enterprise!=null && b.O.OwnDeliveryContracts.Any(x=>x.Supplier.Value==b.Actor &&
                x.ClosedTick==null && x.ItemId==part.ItemId && x.UnprovidedQuantity>0)) continue;
            if (part.ItemId==l.Product && b.Orders(part.ItemId).Any() &&
                !(b.O.ProductionContent is {} port && b.Memory.Avoid(Options.PathKey(port.Terminal),b.Tick)) && !b.O.Equipment.Any(m=>m.Deployed==false)) continue;
            var dest=part.ItemId==l.Product ? l.Output : l.Input;
            if (part.ItemId is "lubricant" or "spare" or "box" && l.Service is {} s) dest=b.Store(new(s.Inventory));
            if (b.Memory.Enterprise!=null && dest==l.Input && !Provision.Accepts(b,l,part.ItemId))
            {
                // После смены рецепта готовый товар может остаться у владельца.
                // Core принимает его на выходе отрасли, даже если его больше не выпускают.
                if (b.Stage<8 || options.Candidates.Any() || b.O.Development is not {} development) continue;
                var store=b.Lines.Where(x=>b.Room(x.Output,part.ItemId)>0 &&
                        b.O.Buildings.Any(site=>site.Id.Value==x.Id && development.Rules.Industries.Any(
                            i=>i.Id==site.TypeId && i.Products.Any(p=>p.ItemId==part.ItemId))))
                    .MinBy(x=>b.Travel(b.O.Participant.Position,x.Output.Position));
                if (store==null) continue;
                l=store;
                dest=l.Output;
            }
            long q=Math.Min(part.Quantity-part.Reserved,b.Room(dest,part.ItemId));
            if (q<=0) continue;
            options.Add(l,"StowCargo","FreeCarrier",part.ItemId,q,q,Math.Max(1,b.Settings.BaseWageMinor*q),0,
                b.Travel(b.O.Participant.Position,dest.Position),0,At(b.O.Participant.Position,dest.Position,Transfer(b.Bag,dest,part.ItemId,q)));
        }
    }
}
