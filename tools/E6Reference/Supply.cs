using Agents.Algorithmic;
using Simulation.Core;
using System.Collections.Immutable;

sealed partial class Bench
{
    VehicleView Buy(string model)
    {
        var listing = Engine.FleetOf(Owner)!.Stock.First(v=>v.ModelId==model);
        Do(new(ActionKind.BuyVehicle,VehicleId:listing.Id));
        s.AdvanceTo(Tick+5);
        return Engine.FleetOf(Owner)!.Vehicles.Single(v=>v.Vehicle.Id==listing.Id);
    }

    // Одинаковая точка передачи в управление. До неё работает только подготовка.
    public string Supply(string id,ControllerSettings settings)
    {
        const int start = 200, duration = 700;
        bool truck = id is "R6" or "R7" or "R7c" or "R7u" or "R7s" or "R8" or "R8a";
        var policy = new Reference(id,new AlgorithmicController(settings,
            AlgorithmicController.RuntimeSeed(d.Seed,Owner.Value),d.Participants.Select(p=>p.Id)));
        s.AttachControllers([policy]);
        var initial = Engine.CapitalOf(Owner);
        Do(new(ActionKind.AcceptProvincialSupport));
        Go(Engine.ProductionContentOf(Owner)!.Terminal);
        Do(new(ActionKind.CollectProvincialSupply));
        if (truck || id=="R5")
        {
            var site = new Cell(3,3);
            Do(new(ActionKind.BuyResource,Target:site,ItemId:"wood"));
            var machine = Buy("extractor_forest_1");
            Go(machine.Position);
            Do(new(ActionKind.BoardVehicle,VehicleId:machine.Vehicle.Id));
            Go(site);
            var unit = new EquipmentId(machine.Vehicle.Id);
            Do(new(ActionKind.PlaceEquipment,Equipment:unit,ItemId:"wood"));
            Do(new(ActionKind.SetEquipmentMode,Equipment:unit,Mode:EquipmentMode.Automatic));
        }
        if (truck) Buy("sputnik20");
        if (id!="R3") Cart();
        Go(Inventory(Line.InputId).Position);
        if (Tick>start) throw new InvalidDataException("Слишком долгая подготовка");
        s.AdvanceTo(start);
        var opening = Engine.ComputeStateHash();
        var before = Engine.CapitalOf(Owner);
        var setup = CashBook();
        var carried = Inventory(Bag).Capacity;
        var bin = Engine.Observe(Owner).OwnEquipment.SingleOrDefault()?.StorageId;
        long stored = bin is null ? 0 : Units(bin.Value,"wood");
        int busy=0,loadedTravel=0,enabled=0;
        var reasons = new Dictionary<string,int>();
        var routes = new Dictionary<string,int>();
        policy.Active = true;
        s.StateSampled += w =>
        {
            var p=w.Participants.Single(x=>x.Id==Owner);
            if(p.Busy) busy++;
            if(p.Destination!=null && w.Inventories.Single(x=>x.Id==p.InventoryId).OccupiedVolume>0) loadedTravel++;
            var e=w.Enterprises.Single(x=>x.Id.Value==8);
            if(e.Enabled) enabled++;
            reasons[e.ReasonCode]=reasons.GetValueOrDefault(e.ReasonCode)+1;
            foreach(var r in Engine.RetailOf(Owner)!.Routes)
                routes[r.State]=routes.GetValueOrDefault(r.State)+1;
        };
        s.AdvanceTo(start+duration);
        Engine.ValidateInvariants();
        var events = Engine.EventsSince(0).Where(x=>x.ActorId==Owner && x.Tick>start).ToArray();
        long Sum(string type,string item) => events.Where(e=>e.Type==type && e.ItemId==item).Sum(e=>e.Quantity);
        var line = Engine.Observe(Owner).OwnEnterprises.Single(x=>x.Id.Value==8);
        var sales = events.Where(x=>x.Type=="CapitalSaleSettled" && x.ItemId=="plank").ToArray();
        var commands = s.CommandTape.Where(x=>x.SubmittedAtTick>=start).ToArray();
        var failures = commands.Where(c=>Engine.Result(c.Command.CommandId)?.Status==ResultStatus.Rejected)
            .GroupBy(c=>c.Command.Action.Kind+"/"+Engine.Result(c.Command.CommandId)!.ReasonCode).ToDictionary(g=>g.Key,g=>g.Count());
        var actions = commands.GroupBy(c=>c.Command.Action.Kind).ToDictionary(g=>g.Key,g=>g.Count());
        var turns = s.ControllerTurnMetadata.Where(t=>t.CommandIds.Length>0).ToArray();
        var completed = events.Where(x=>x.Type=="RouteCompleted").Select(x=>x.Tick).ToArray();
        var milestones = events.Where(x=>x.Type is "RouteConfigured" or "VehicleAssigned" or "RouteCancelled" or "RouteReview")
            .Select(x=>new{x.Tick,x.Type,x.ReasonCode}).ToArray();
        var cycles = events.Where(x=>x.Type=="ProductionCompleted" && x.ItemId=="plank").Select(x=>x.Tick).ToArray();
        var summary = new { id, config = Digest(d), initial, setup, before, carried, stored, start, opening, ticks=Tick,
            duration, policy = id is "R8" or "R8a"?settings:null, busy, loadedTravel, enabled, reasons, routes,
            output=Sum("ProductionCompleted","plank"), cycles, workDone=line.WorkDone, line.RecipeId,
            imported=Sum("ImportPurchased","wood"),woodByTruck=Sum("RouteUnloaded","wood"),
            woodConsumed=Sum("ProductionBatchStarted","wood"), shelf=Sum("ShelfReplenished","plank"),
            exported=Sum("CapitalSaleSettled","plank"),gross=sales.Sum(x=>x.AmountMinor),
            saleTicks=sales.Select(x=>x.Tick).ToArray(), completed, milestones, actions, failures,
            decisions=turns.GroupBy(t=>t.Decision.Goal).ToDictionary(g=>g.Key,g=>g.Count()),
            cashBook=CashBook(start),cash=Cash,capital=Engine.CapitalOf(Owner),
            finalStocks=Engine.Observe(Owner).OwnInventories.Where(i=>i.Stock.Length>0)
                .Select(i=>new{i.Id.Value,i.Position,i.Stock}).ToArray(),
            hash=Engine.ComputeStateHash(),controllers=s.ComputeControllerStateHash(),tape=Digest(s.CommandTape) };
        Write(summary);
        return opening;
    }
}

// Изолированная политика не видит журнал, инспектор и чужие товары.
// Настоящий контроллер получает собственный feedback на каждом барьере.
// Эталон дополнительно ограничен одной командой строго раз в пять тиков.
sealed class Reference(string id,AlgorithmicController medium) : IController
{
    public ParticipantId Actor => medium.Actor;
    public bool UsesEconomicPlanning => true;
    public bool Active { get; set; }
    bool assigned;
    public ControllerCheckpoint Capture() => id is "R8" or "R8a" ? medium.Capture()
        : new("e6-reference",1,Actor,System.Text.Json.JsonSerializer.Serialize(new { id,Active }),[]);
    public void CommandSubmitted(string commandId)
    {
        if(assigned) assigned = false;
        else if(id is "R8" or "R8a") medium.CommandSubmitted(commandId);
    }
    public ControllerDecision Decide(ControllerObservation o, ImmutableArray<CommandResult> feedback)
    {
        if (!Active) return new("Setup","Preparation",[],false);
        // Замена только первого решения. Штатный контроллер не получает чужой идентификатор команды.
        if (id=="R8a" && o.Tick==200)
        {
            assigned = true;
            return new("AssignTruck","SingleIntervention",[new(ActionKind.AssignVehicle,
                Enterprise:o.Enterprises.Single().Id,VehicleId:o.Fleet!.Vehicles.Single(x=>x.Model.Id=="sputnik20").Vehicle.Id)]);
        }
        if (id is "R8" or "R8a") return medium.Decide(o,feedback);
        if (o.Tick%5 != 0 || o.Participant.Busy) return new("Wait","IntervalOrBusy",[],false);
        var a = Next(o);
        return a is null ? new("Wait","NoTask",[],false) : new(id,a.Kind.ToString(),[a]);
    }
    static long Free(ControllerInventory i,string item) => i.Stock.Where(row=>row.ItemId==item).Sum(row=>row.Quantity-row.Reserved);
    GameAction? Next(ControllerObservation o)
    {
        var e = o.Enterprises.Single();
        ControllerInventory Inv(InventoryId key) => o.Inventories.Single(i=>i.Id==key);
        var bag = Inv(o.Participant.InventoryId);
        if(bag.Stock.Any(x=>x.Reserved>0)) return null;
        var input = Inv(e.InputId);
        var output = Inv(e.OutputId);
        var shop = o.Buildings.Single(x=>x.Kind==BuildingKind.Shop);
        var truck = o.Fleet!.Vehicles.SingleOrDefault(v=>v.Model.Id=="sputnik20");
        var machine = o.Equipment.SingleOrDefault();
        if (truck!=null)
        {
            if (truck.Logistics.Value==0)
                return new(ActionKind.AssignVehicle,Enterprise:e.Id,VehicleId:truck.Vehicle.Id);
            if (id=="R7s" && !o.Retail!.Offers.Any(x=>x.Shelf.Shop==shop.Id.Value && x.Shelf.Item=="plank"))
                return new(ActionKind.SetShelf,Building:shop.Id,ItemId:"plank",Enabled:true,UnitPriceMinor:185,StockTarget:new(42,12));
            if (o.Retail!.Routes.Length==0)
            {
                CargoAction raw = new(input.Id.Value,"wood",false);
                List<FreightStop> stops = [new([new(machine!.StorageId.Value,"wood",true)])];
                if (id=="R6") stops.Add(new([raw]));
                else
                {
                    stops.Add(new([raw,new(output.Id.Value,"plank",true,0,true)]));
                    stops.Add(new([new(id=="R7s"?shop.InputId.Value:0,"plank",false)]));
                }
                return new(ActionKind.SetItinerary,VehicleId:truck.Vehicle.Id,
                    Route:new("Лес и цех",[..stops],Dispatch:new(50,20,6,Urgent:id!="R7u")));
            }
            // Контрфакт для R7. После назначения освободить клетку входного склада.
            if (id!="R7" && o.Participant.Position==input.Position && bag.OccupiedVolume==0 &&
                (id!="R6" || Free(output,"plank")==0)) return new(ActionKind.MoveTo,Target:new(14,2));
            if (id!="R6") return null;
        }

        GameAction At(Cell target,GameAction action) => o.Participant.Position==target ? action : new(ActionKind.MoveTo,Target:target);
        GameAction Transfer(ControllerInventory from,ControllerInventory to,string item,long q) =>
            new(ActionKind.Transfer,Source:from.Id,Destination:to.Id,ItemId:item,Quantity:q);
        long wood = Free(bag,"wood"), planks = Free(bag,"plank");
        if (wood>0) return At(input.Position,Transfer(bag,input,"wood",wood));
        var order = o.CapitalOffers.Where(x=>x.ItemId=="plank" && x.RemainingQuantity>0 &&
            (x.ExpiresAtTick is null || x.ExpiresAtTick>o.Tick)).OrderByDescending(x=>x.UnitPriceMinor).FirstOrDefault();
        if (planks>0) return order==null ? null : At(order.Position,new(ActionKind.SellAvailableToCapital,
            ItemId:"plank",Quantity:Math.Min(planks,order.RemainingQuantity),OfferId:order.Id));
        long Capacity(string item) => bag.Capacity / o.Map.Items.Single(i=>i.Id==item).UnitVolume;
        long ready = Free(output,"plank");
        if (order!=null && (ready>=Capacity("plank") || ready>0 && (truck!=null || ready>=24)))
            return At(output.Position,Transfer(output,bag,"plank",Math.Min(Capacity("plank"),ready)));
        if (truck!=null) return null;
        if (machine!=null)
        {
            var bin = Inv(machine.StorageId);
            var q = Math.Min(Free(bin,"wood"),Capacity("wood"));
            return q==0 ? null : At(bin.Position,Transfer(bin,bag,"wood",q));
        }
        // В естественной паре учитываются все ничейные клетки с достаточным запасом.
        bool Allows(ResourceSiteView x) => id=="N2" ? ResourceRightsRules.Manual(ResourceRightsRules.Applies(o.Economics?.ResourceRights),
            x.Public,x.Owner?.Value,x.Tenant?.Value,x.LeaseUntil,Actor.Value,o.Tick) : x.Public;
        var site = o.Resources.Where(x=>x.ItemId=="wood" && Allows(x) &&
            x.Stock-x.Reserved>=(id=="N2"?Capacity("wood"):1))
            .OrderBy(x=>Math.Abs(x.Position.X-input.Position.X)+Math.Abs(x.Position.Z-input.Position.Z)).FirstOrDefault();
        return site==null ? null : At(site.Position,new(ActionKind.Harvest,ItemId:"wood",Quantity:Math.Min(Capacity("wood"),site.Stock-site.Reserved)));
    }
}
