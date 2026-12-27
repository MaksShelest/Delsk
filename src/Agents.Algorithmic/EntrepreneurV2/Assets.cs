using Simulation.Core;
using static Agents.Algorithmic.Execution;

namespace Agents.Algorithmic;

internal static class Assets
{
    internal static void Operate(Business b,Options options,Line l)
    {
        var o=b.O;
        if (!b.Settings.LogisticsEnabled || o.Fleet is not {} fleet) return;
        var system=o.OwnLogistics.FirstOrDefault(x=>x.EnterpriseId==l.Plant.Id && (b.Living==null || x.VehicleId>0));
        long value=Math.Max(l.Margin,l.Price*l.Recipe.OutputQuantity/2);
        var route=system==null ? null : o.Retail?.Routes.FirstOrDefault(x=>x.Vehicle==system.VehicleId);
        if (system==null && fleet.Vehicles.FirstOrDefault(v=>v.Model.EquipmentTypeId==null && !v.Model.MaterialsOnly &&
            v.Logistics.Value==0 && v.Vehicle.Driver==0 && v.State!="ServiceReserved") is {} truck && o.Economics?.Industry?.Automation==true)
            options.Add(l,"AssignTruck","IdleTruck",l.Product,1,0,value,0,1,0,
                [new(ActionKind.AssignVehicle,Enterprise:l.Plant.Id,VehicleId:truck.Vehicle.Id)]);
        if (system!=null && (l.Plant.Delegation?.Policy.Fleet!=true || CollectionRoute.Supports(b,l) ||
            b.Portfolio?.Limits.Any(x=>x.Plant==l.Id && x.Reason is "MineFull" or "MissingRoute" or "SlowRoute")==true) && o.Retail!=null && b.Cash>=o.LogisticsRules.WageMinor*60)
        {
            bool stale=route!=null && b.Memory.RouteStalled(system.VehicleId,b.Tick,b.CrisisTicks*3);
            var driver=o.EmploymentGroups.FirstOrDefault(g=>g.Id==system.GroupId);
            if (route?.State=="NoDriver" && stale && driver is { PendingWageMinor:null } &&
                driver.WageMinor<b.Settings.MaximumWageMinor && b.Tick>=b.Memory.WageReview)
            {
                long wage=Math.Min(b.Settings.MaximumWageMinor,driver.WageMinor+b.Settings.WageRaiseMinor);
                options.Add(l,"HireDriver","NoDriver",l.Product,1,0,value,wage*10,1,10,
                    [new(ActionKind.SetWage,Group:driver.Id,WageMinor:wage)]);
            }
            Freight.Route(b,options,l,system,route,value);
        }
        foreach (var part in l.Recipe.Ingredients)
        {
            foreach (var machine in o.Equipment.Where(m=>o.EquipmentTypes.Any(t=>t.Id==m.TypeId && t.Accepts(part.ItemId))))
            {
                if (machine.Deployed==false)
                {
                    if (b.Bag.OccupiedVolume>0 || machine.Motion!=null) continue;
                    var vehicle=fleet.Vehicles.First(v=>v.Vehicle.Id==machine.Id.Value);
                    var plan=Extraction.Planned(b,l,part.ItemId,vehicle.Model,machine) ??
                        Resources.Best(b,l,part.ItemId,vehicle.Model,machine);
                    void Release()
                    {
                        if (vehicle.Vehicle.Driver==b.Actor)
                            options.Add(l,"LeaveMachine","NoSafeVehiclePath",part.ItemId,1,0,value,0,1,0,
                                [new(ActionKind.LeaveVehicle,VehicleId:machine.Id.Value)]);
                    }
                    if (plan==null) { Release(); options.Exclude("Deploy","NoSafeVehiclePath",l); continue; }
                    if (plan.Purchase>b.Cash-b.Reserve || plan.Purchase>0 && vehicle.Vehicle.Driver==b.Actor) { Release(); continue; }
                    var site=plan.Site;
                    var job=Operations.Builder(b).DeployStrategicEquipment(o,machine,site);
                    if (job==null) { Release(); continue; }
                    GameAction[] steps=[..job.Steps.Select(s=>s.Action)];
                    if (site.Owner==o.Participant.Id && o.Economics?.Handcart?.Attached==true)
                        steps=[new(ActionKind.ParkHandcart),..steps];
                    options.Add(l,plan.Purchase>0?"AcquireSite":"Deploy","PackedMachine",part.ItemId,part.Quantity,site.Stock-site.Reserved,
                        value*Math.Max(1,l.Paid/l.Recipe.OutputQuantity)*(o.Economics?.EnterpriseSupply?.InvestmentHorizonTicks ?? 24000)/1000,plan.Purchase,plan.Walk+plan.Drive,5,
                        steps,"deploy:"+Options.PathKey(site.Position));
                    continue;
                }
                if (!o.Resources.Any(r=>r.Position==machine.Position && r.ItemId==part.ItemId)) continue;
                var siteNow=o.Resources.First(r=>r.Position==machine.Position && r.ItemId==part.ItemId);
                var level=o.EquipmentTypes.First(t=>t.Id==machine.TypeId).Levels.First(x=>x.Level==machine.Level).ForResource(part.ItemId);
                if (siteNow.Stock-siteNow.Reserved<level.CycleQuantity && machine.CycleId==0 &&
                    b.Memory.Stalled("mine:"+machine.Id.Value,b.Tick)>b.CrisisTicks &&
                    Business.Free(b.Store(machine.StorageId),part.ItemId)<part.Quantity &&
                    Resources.Yield(siteNow,b.Tick,0,2*b.CrisisTicks,level.CycleQuantity,level.CycleTicks)<part.Quantity &&
                    Resources.Best(b,l,part.ItemId,fleet.Vehicles.First(v=>v.Vehicle.Id==machine.Id.Value).Model,machine) is {} next &&
                    Resources.Yield(next.Site,b.Tick,next.Drive,2*b.CrisisTicks,level.CycleQuantity,level.CycleTicks)>=part.Quantity)
                {
                    var pack=At(o.Participant.Position,machine.Position,new(ActionKind.PackEquipment,Equipment:machine.Id));
                    if (machine.Mode!=EquipmentMode.Off) pack=[new(ActionKind.SetEquipmentMode,Equipment:machine.Id,Mode:EquipmentMode.Off),..pack];
                    options.Add(l,"Relocate","Depleted",part.ItemId,part.Quantity,0,value*2,0,next.Walk+next.Drive,5,pack);
                    continue;
                }
                if (machine.Mode!=EquipmentMode.Automatic && b.Cash>0)
                    options.Add(l,"Automate","IdleMachine",part.ItemId,part.Quantity,0,value,0,1,0,
                        [new(ActionKind.SetEquipmentMode,Equipment:machine.Id,Mode:EquipmentMode.Automatic)]);
            }
        }
    }

    internal static void Invest(Business b,Options options,Proposal p)
    {
        var o=b.O;
        bool retail=p.Goal=="UpgradeShop" && b.Portfolio?.ReviewRetail==true;
        var l=b.Lines.FirstOrDefault(x=>x.Id==p.Plant && (retail || x.Product==p.Product));
        if (l==null || !retail && (l.Full || l.Blocker=="NoBoxes") || b.Cash<b.Reserve+p.Cost) return;
        GameAction[] steps;
        int weight=b.Settings.ExpansionWeight;
        if (p.Goal=="UpgradeShop")
        {
            var shop=o.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop && x.Position==p.Site);
            if (shop==null || o.Retail is not {} market ||
                market.Service.FirstOrDefault(s=>s.Id==shop.Id.Value && s.Kind=="shop") is not {} bay) return;
            var next=o.BuildingTypes.First(t=>t.Id==shop.TypeId).Levels.FirstOrDefault(x=>x.Level==shop.Level+1);
            if (next==null || market.Offers.Count(x=>x.Shelf.Shop==shop.Id.Value)<market.Slots(shop.Level)) return;
            var stage=b.Store(new(bay.Inventory));
            foreach (var part in next.Materials)
            {
                long have=Business.Free(stage,part.ItemId)+Business.Free(b.Store(shop.InputId),part.ItemId);
                if (have>=part.Quantity) continue;
                Supply.Source(b,options,l,stage,part.ItemId,part.Quantity-have,"ShopMaterials",p.Benefit-p.Cost,false,have);
                return;
            }
            weight=b.Settings.UpgradeWeight ?? weight;
            var upgrade=new GameAction(ActionKind.UpgradeBuilding,Building:shop.Id);
            steps=retail ? [upgrade] : At(o.Participant.Position,shop.Position,upgrade);
        }
        else if (p.Model!="")
        {
            if (o.Fleet is not {} f || !f.OwnRequests.IsEmpty || !f.CatalogWaits.IsDefaultOrEmpty ||
                (b.Plan==null || p.Goal!="BuyTruck" || o.OwnLogistics.Any(x=>x.EnterpriseId==l.Plant.Id && (b.Living==null || x.VehicleId>0))) &&
                f.Vehicles.Any(v=>v.Model.Id==p.Model) && !Extraction.CanRepeat(b,p)) return;
            weight=p.Goal=="BuyMachine" ? b.Settings.EquipmentWeight ?? weight : b.Settings.TransportWeight ?? weight;
            var order=new GameAction(ActionKind.BuyVehicle,VehicleId:f.Stock.FirstOrDefault(s=>s.ModelId==p.Model)?.Id ?? 0,
                EquipmentTypeId:p.Model);
            steps=o.Retail==null ? At(o.Participant.Position,f.Dealer,order) : [order];
        }
        else
        {
            var building=o.Buildings.First(x=>x.Id.Value==l.Id);
            var type=o.BuildingTypes.First(t=>t.Id==building.TypeId);
            if (o.Development==null || o.Development.Projects.Any(x=>x.BuildingId==l.Id)) return;
            weight=b.Settings.UpgradeWeight ?? weight;
            if (p.Goal=="OutfitWorkshop")
            {
                if (type.WorkshopOutfit is not {} outfit || l.Plant.Workshops.Length+l.Plant.Installations.Length>=
                    type.Levels.First(x=>x.Level==building.Level).WorkshopSlots) return;
                foreach (var m in outfit.Materials)
                {
                    long have=Business.Free(l.Input,m.ItemId);
                    if (have>=m.Quantity) continue;
                    Supply.Source(b,options,l,l.Input,m.ItemId,m.Quantity-have,"WorkshopMaterials",p.Benefit-p.Cost,false,have);
                    return;
                }
                steps=At(o.Participant.Position,l.Input.Position,new(ActionKind.OutfitWorkshop,Enterprise:l.Plant.Id));
            }
            else
            {
                var next=type.Levels.FirstOrDefault(x=>x.Level==building.Level+1);
                if (next==null) return;
                // Fetch общего построителя не покупает недостающие материалы
                // в режиме свободной торговли. Сначала довозим их командами V2.
                foreach (var m in next.Materials)
                {
                    long have=Business.Free(l.Input,m.ItemId);
                    if (have>=m.Quantity) continue;
                    Supply.Source(b,options,l,l.Input,m.ItemId,m.Quantity-have,"ExpansionMaterials",
                        p.Benefit-p.Cost,false,have);
                    return;
                }
                var job=Operations.Builder(b).DevelopmentCandidates(o with { Buildings=[building] })
                    .FirstOrDefault(c=>c.Goal=="ExpandEnterprise");
                if (job==null)
                {
                    options.Exclude("ExpandEnterprise","NoConstructionStep",l);
                    return;
                }
                steps=[..job.Steps.Select(s=>s.Action)];
            }
        }
        bool committing=steps[^1].Kind is ActionKind.BuyVehicle or ActionKind.OutfitWorkshop or ActionKind.UpgradeBuilding;
        var project=new Project(l.Id,p.Goal,retail?p.Product:l.Product,p.Cost,p.Benefit,p.Horizon,b.Tick,l.Paid,b.Cash,
            Status:p.Model==""?"Pending":"Ordered", Model:p.Model, BaselineBatches:l.Plant.CompletedBatches,
            BusyBefore:b.Memory.BusyTicks, Requested:b.Tick, InitialLevel:l.Plant.Level,
            InitialLines:l.Plant.Workshops.Length);
        if (b.Memory.Economy!=null)
        {
            var shop=p.Goal=="UpgradeShop" ? o.Buildings.Single(x=>x.Id==steps[^1].Building) : null;
            project=project with {InitialLevel=shop?.Level??l.Plant.Level, Asset=shop?.Id.Value??0,
                Evidence=ProjectEvidence.Start(b,l,shop,retail?p.Product:null), Requested=-1};
        }
        // Сопоставляем сроки окупаемости, а не весь будущий поток с одной поездкой.
        // Капитальная операция занимает владельца только при оформлении и вводе.
        // Сравниваем долю результата за рабочее окно с ближайшей ручной альтернативой.
        long setup=steps.Length*b.Settings.DecisionIntervalTicks+
            (!retail && p.Site is {} site ? b.Travel(l.Input.Position,site) : 0);
        long equivalent;
        if (b.Recovery!=null)
        {
            long delay=p.Entry?.Ready??Economics.Commissioning(b,p,steps,setup);
            var entry=p.Entry??new Commission(delay,setup,delay+Flow.Cycle(l),0,0,0);
            if (p.Goal!="BuyMachine") p=p with { Benefit=Economics.InvestmentBenefit(p,delay) };
            equivalent=entry.Owner;
            project=project with { Forecast=p.Benefit,Entry=entry };
        }
        else if (b.Memory.Economy!=null)
        {
            // Доход проекта уже за вычетом эксплуатации. Сравнение по темпу возврата
            // на горизонте проекта, без связи с периодичностью кадровых решений.
            long delay=Economics.Commissioning(b,p,steps,setup);
            p=p with { Benefit=Economics.InvestmentBenefit(p,delay) };
            equivalent=Math.Max(1,p.Horizon-10);
            project=project with { Forecast=p.Benefit };
        }
        else
        {
            equivalent=(setup+10)*p.Horizon/Math.Max(1,10*b.Settings.WageReviewTicks)-10;
            if (b.Preparing(l)) equivalent=setup;
        }
        if (p.Model!="" && b.Bag.OccupiedVolume>0 && o.Retail==null) return;
        options.Add(l,p.Goal,"PositiveReturn",p.Product,p.Cost,b.Cash-b.Reserve,p.Benefit,p.Cost,Math.Max(1,equivalent),p.Risk,steps,
            weight:weight,project:committing ? project : null);
    }
}
