using System.Text.Json;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Plan = Agents.Algorithmic.AlgorithmicController.ResearchInvestment;

// Контрфактическая серия. Ветки начинают с одного полного checkpoint.
// До развилки два собственника временно откладывают капитальные вложения.
internal static class InvestmentStudy
{
    private static readonly ParticipantId Owner = new(2);
    private static readonly ParticipantId Carrier = new(4);
    private const int Horizon = 10000;
    private static void Step(GameSession session, ResearchElectionPolicy policy, long end)
    {
        session.Step();
        policy.ResolveBoundary(session,new(1),end,false);
    }

    private static void Prepare(string file,string save,ulong seed,string? mapFile = null)
    {
        var profile = EconomyProfile.Load(file);
        var balance = VNextBalanceReader.Load("config/vnext/balance.b1.json");
        if (!balance.IsValid || profile.VNext?.FullBalanceSha256 != balance.Sha256 ||
            (mapFile is null ? profile.Id != RealEconomyV12.ProfileId :
             profile.Id is not ("real-economy-v1-3" or VNextLabEconomyProfile.CustomId) ||
             profile.World.Rules.EnterpriseSupply?.Continuous is null))
            throw new ArgumentException("Expected 1.2 or a continuous supply study with matching balance");
        var map = RunArtifacts.LoadScenario(mapFile ?? "scenarios/vnext/long-tract-v2.json",profile);
        var game = OrdinaryNewGame.Resolve(map,profile,new(3,Seed:seed,StartingIndustry:"woodworking"),
            vnextBalance:balance.Balance);
        var session = new GameSession(new SimulationEngine(game.Scenario));
        AutonomousRun.Configure(session,game.Scenario,"scenarios/baseline-controllers.json",
            economics:profile,ordinary:game);
        session.VisitControllers(c =>
        {
            if (c.Actor == Owner || c.Actor == Carrier)
                ((AlgorithmicController)c).InvestmentStudy = _ => new();
        });
        var elections = new ResearchElectionPolicy(false,"self",true);
        while (session.Engine.Tick < 15000)
        {
            Step(session,elections,25000);
            if (session.Engine.Tick % 500 != 0) continue;
            var w = session.Engine.Inspect();
            long Available(ParticipantId id) => w.Accounts.Single(a => a.Id == w.Participants.Single(p => p.Id == id).AccountId).AvailableMinor;
            Console.Error.WriteLine($"{w.Tick} {Available(Owner)} {Available(Carrier)}");
            if (w.Tick < 4000 || Available(Owner) < 125000 || Available(Carrier) < 45000) continue;
            CheckpointStore.Save(session,save);
            return;
        }
        throw new InvalidOperationException("Insufficient freely earned capital");
    }

    // Номер модели задаёт исследователь. Цену и конкретный экземпляр берём
    // из наблюдений. Во время аукциона и ожидания каталога работа продолжается.
    private static GameAction? Purchase(ControllerObservation o, string model)
    {
        var f = o.Fleet!;
        if (f.Vehicles.Any(v => v.Model.Id == model) || !f.OwnRequests.IsEmpty ||
            !f.CatalogWaits.IsDefaultOrEmpty || o.Account.AvailableMinor < f.Models.Single(v => v.Id == model).PriceMinor ||
            o.Inventories.Single(i => i.Id == o.Participant.InventoryId).OccupiedVolume != 0) return null;
        if (o.Participant.Position != f.Dealer) return new(ActionKind.MoveTo,Target:f.Dealer);
        return new(ActionKind.BuyVehicle,VehicleId:f.Stock.FirstOrDefault(s => s.ModelId == model)?.Id ?? 0,EquipmentTypeId:model);
    }

    private const string Small = "sputnik20";
    private static Plan TransportService(ControllerObservation o)
    {
        var car = o.Fleet!.Vehicles.FirstOrDefault(v => v.Model.Id == Small);
        if (car is null) return new(Purchase(o,Small));
        long id = car.Vehicle.Id;
        if (!o.Services!.OwnListings.Contains(id))
            return new(new(ActionKind.SetDeliveryService,VehicleId:id,Enabled:true));
        if (!o.Services.Execution!.Crews.Any(x => x.Vehicle == id && x.Enabled))
            return new(new(ActionKind.SetServiceAutomation,VehicleId:id,Enabled:true));
        return new();
    }

    private static Plan Choice(ControllerObservation o,char branch,long start)
    {
        if (o.Participant.Id == Carrier) return branch == 'F' ? TransportService(o) : new();
        var e = o.Enterprises.Single();
        if (branch == 'A' || branch == 'H' && o.Tick - start < 3000) return new();
        if (branch == 'G') return new(Expand:e.Level == 1 || e.Level == 2 && e.Workshops.Length == 1);
        if (branch is 'B' or 'C') return new(Purchase(o,branch == 'B' ? Small : "muravey70"),UseFleet:true);
        if (o.Equipment.IsEmpty) return new(Purchase(o,"extractor_dairy_1"));
        if (o.Equipment[0] is { Deployed:true, Mode:EquipmentMode.Automatic })
        {
            if (branch is 'E' or 'H') return new(Purchase(o,Small),UseFleet:true);
            if (branch == 'F' && o.EconomicOpportunities is { } opportunities &&
                !o.Services!.OwnOrders.Any(s => s.Customer == Owner && s.Active))
            {
                var q = opportunities.ServiceQuotes.FirstOrDefault(q => q.Terms.Destination == e.InputId &&
                    q.Terms.Source == o.Equipment[0].StorageId && q.Terms.ItemId == "milk" && q.Terms.Quantity >= 6 &&
                    q.FeeMinor <= o.Account.AvailableMinor);
                if (q is not null)
                {
                    var t = q.Terms;
                    return new(new(ActionKind.RequestDeliveryService,VehicleId:t.VehicleId,Source:t.Source,
                        Destination:t.Destination,ItemId:t.ItemId,Quantity:t.Quantity,ServiceQuote:q.Token));
                }
            }
        }
        return new(UseFleet:true);
    }

    private static void Continue(string save,StreamWriter writer,char branch,int ticks)
    {
        var session = CheckpointStore.Load(save).Session;
        var engine = session.Engine;
        long start = engine.Tick;
        string world = engine.ComputeStateHash();
        string controllers = session.ComputeControllerStateHash();
        session.RestoreControllers(c => AlgorithmicController.Restore(c));
        if (session.ComputeControllerStateHash() != controllers || engine.ComputeStateHash() != world)
            throw new InvalidOperationException("Checkpoint drift");
        session.VisitControllers(c =>
        {
            if (c.Actor == Owner || c.Actor == Carrier)
                ((AlgorithmicController)c).InvestmentStudy = o => Choice(o,branch,start);
        });
        var before = engine.Inspect();
        var participant = before.Participants.Single(p => p.Id == Owner);
        var account = participant.AccountId;
        if (before.Enterprises.Single(e => e.OwnerId == Owner).RecipeId != "make_cheese" ||
            engine.HandcartOf(Owner) is null || before.Equipment.Any(m => m.OwnerId == Owner))
            throw new ArgumentException("Expected a dairy with a handcart");
        long busy = 0, dry = 0, constrained = 0, noMoney = 0;
        var stages = new SortedDictionary<string,long>(StringComparer.Ordinal);
        long empty = 0, stoppedWithStock = 0, stalled = 0, reserved = 0, maximum = 0, drivers = 0;
        bool first = true;
        long firstCycle = 0, firstDeparture = 0, firstReceipt = 0;
        var begin = before.Accounts.Single(a => a.Id == account);
        long minimum = begin.AvailableMinor;
        var initial = engine.CapitalOf(Owner);
        var offset = engine.HistoryCounts;
        var errors = new Dictionary<string,int>();
        session.ControllerDecided += t =>
        {
            if (t.Actor != Owner && t.Actor != Carrier) return;
            foreach (var f in t.Feedback.Where(f => f.Status == ResultStatus.Rejected))
            {
                string key = t.Actor.Value + "." + f.ReasonCode;
                errors[key] = errors.GetValueOrDefault(key)+1;
            }
        };
        session.AggregateOnly = w =>
        {
            var owner = w.Participants.Single(p => p.Id == Owner);
            var e = w.Enterprises.Single(e => e.OwnerId == Owner);
            var money = w.Accounts.Single(a => a.Id == account).AvailableMinor;
            minimum = Math.Min(minimum,money);
            if (money == 0) noMoney++;
            if (owner.Busy) busy++;
            if (!w.CapitalOffers.Any(x => x.ItemId == "cheese" && x.RemainingQuantity > 0)) constrained++;
            dry += e.Workshops.Count(u => u.ReasonCode == "NoInputs");
            // Время измеряется фактическими тактами. Наличие водителя и грузовика само по себе
            // не доказывает полезную работу. Ожидаемые остатки смотрим только на собственных машинах.
            if (engine.EconomyRules.EnterpriseSupply?.Continuous is null) return;
            foreach (var l in w.Logistics.Where(l => l.OwnerId == Owner))
            {
                if (l.Trip?.ItemId != "milk") continue;
                stages[l.Trip.State] = stages.GetValueOrDefault(l.Trip.State) + 1;
                if (firstDeparture == 0) firstDeparture = w.Tick;
                if (firstReceipt == 0 && l.Trip.Freight?.Received > 0) firstReceipt = w.Tick;
                drivers += w.EmploymentGroups.Single(g => g.Id == l.GroupId).Headcount;
            }
            var machine = w.Equipment.FirstOrDefault(m => m.OwnerId == Owner);
            if (machine is null) return;
            var milk = w.Inventories.Single(i => i.Id == machine.StorageId).Stock.FirstOrDefault(x => x.ItemId == "milk");
            if (firstCycle == 0 && milk?.Quantity > 0) firstCycle = w.Tick;
            if (e.Workshops.Any(u => u.ReasonCode == "NoInputs"))
            {
                if (first) { first = false; stalled = 0; }
                maximum = Math.Max(maximum, ++stalled);
                if (milk == null || milk.Quantity == 0) ++empty;
                else if (milk.Reserved == milk.Quantity) ++reserved;
                else ++stoppedWithStock;
            }
            else first = true;
        };
        var elections = new ResearchElectionPolicy(false,"self",true);
        while (engine.Tick < start + ticks)
        {
            Step(session,elections,start+ticks);
            long elapsed = engine.Tick-start;
            if (elapsed is not (1000 or 3000 or 5000 or Horizon) && elapsed != ticks) continue;
            var w = engine.Inspect();
            var e = w.Enterprises.Single(e => e.OwnerId == Owner);
            var cash = w.Accounts.Single(a => a.Id == account);
            var events = engine.EventsSince(offset.Events);
            var mine = events.Where(x => x.ActorId == Owner).ToArray();
            var sales = mine.Where(x => x.ItemId == "cheese" && x.AmountMinor > 0 &&
                x.Type is "CapitalSaleSettled" or "ProvincialOutputPurchased" or "DeliveryReceived" or "ResidentPurchase" or "DurablePurchase" or "MunicipalFood").ToArray();
            var capital = engine.CapitalOf(Owner);
            var ledger = engine.Ledger().Skip(offset.Postings).ToArray();
            Dictionary<string,long> Amounts(bool debit) => ledger.Where(r => (debit ? r.DebitAccount : r.CreditAccount) == account)
                .GroupBy(r => r.Reason.Split(':')[0]).ToDictionary(g => g.Key,g => g.Sum(r => r.AmountMinor));
            var paid = Amounts(true);
            var received = Amounts(false);
            if (begin.BalanceMinor+received.Values.Sum()-paid.Values.Sum() != cash.BalanceMinor)
                throw new InvalidOperationException("Ledger mismatch");
            var orders = engine.InspectServices()!.Orders.Where(s => s.Customer == Owner && s.CreatedTick > start).ToArray();
            var service = events.Where(x => x.Type == "ServicePartDelivered" && orders.Any(s => s.Id == x.EntityId)).ToArray();
            var row = new
            {
                branch, start, elapsed, engine.ConfigHash, world, controllers, initial, begin.BalanceMinor, capital,
                change = capital.TotalMinor-initial.TotalMinor, cashChange = cash.BalanceMinor-begin.BalanceMinor,
                minimum, noMoney, freeTicks = elapsed-busy, dry, constrained, e.Level, workshops = e.Workshops.Length,
                output = mine.Where(x => x.Type == "ProductionCompleted").Sum(x => x.Quantity),
                sold = sales.Sum(x => x.Quantity), revenue = sales.Sum(x => x.AmountMinor),
                payments = paid, receipts = received,
                purchases = mine.Where(x => x.Type == "VehiclePurchased").Select(x => new { x.Tick, x.ItemId,x.AmountMinor }),
                cycles = mine.Count(x => x.Type == "EquipmentCycleCompleted"),
                inbound = mine.Where(x => x.Type == "LogisticsInputReceived").Sum(x => x.Quantity),
                trips = mine.Count(x => x.Type == "LogisticsTripCompleted"),
                orders = orders.Length, serviced = service.Sum(x => x.Quantity), fee = service.Sum(x => x.AmountMinor),
                carrierInvestment = events.Where(x => x.ActorId == Carrier && x.Type == "VehiclePurchased").Sum(x => x.AmountMinor),
                errors
            };
            var line = JsonSerializer.Serialize(row,SimulationJson.Options);
            if (engine.EconomyRules.EnterpriseSupply?.Continuous is not null)
            {
                var node = System.Text.Json.Nodes.JsonNode.Parse(line)!;
                node["supply"] = JsonSerializer.SerializeToNode(new { stages, drivers, empty, reserved, stoppedWithStock,
                    maximum, firstCycle, firstDeparture, firstReceipt,
                    milkTrips = mine.Count(x => x.ItemId == "milk" && x.Type == "LogisticsTripCompleted"),
                    milkCost = mine.Where(x => x.ItemId == "milk" && x.Type == "LogisticsTripCompleted").Sum(x => x.AmountMinor)
                }, SimulationJson.Options);
                line = node.ToJsonString(SimulationJson.Options);
            }
            writer.WriteLine(line);
            writer.Flush();
            Console.Error.WriteLine($"{branch} +{elapsed} paid={row.sold} net={row.change} trips={row.trips} service={row.serviced}");
        }
    }

    // Отдельная проверка внутреннего рынка. Обе стороны самостоятельно
    // зарабатывают на торг и сами решают, выгодно ли принимать заказ.
    private static Plan OpenShops(ControllerObservation o)
    {
        if (o.Tick < 900 || o.Enterprises.Length != 1) return new();
        if (o.TradingParticipants.Contains(o.Participant.Id))
            return new(Expand:o.TradingParticipants.Length >= 2 && o.Participant.Id == Owner && o.Enterprises[0].Level < 2);
        if (o.Account.AvailableMinor < 22000) return new();
        var bag = o.Inventories.Single(i => i.Id == o.Participant.InventoryId);
        long wood = bag.Stock.FirstOrDefault(x => x.ItemId == "wood")?.Quantity ?? 0;
        if (wood < 10)
        {
            if (bag.OccupiedVolume > 0) return new();
            var grove = o.Resources.Where(r => r.Public && r.ItemId == "wood" && r.Stock-r.Reserved >= 10)
                .OrderBy(x => Math.Abs(x.Position.X-o.Participant.Position.X)+Math.Abs(x.Position.Z-o.Participant.Position.Z))
                .FirstOrDefault();
            if (grove is null) return new();
            return o.Participant.Position == grove.Position ? new(new(ActionKind.Harvest,ItemId:"wood",Quantity:10))
                : new(new(ActionKind.MoveTo,Target:grove.Position));
        }
        var site = o.Plots.Where(p => p.IsShopSite).OrderBy(p => p.Id.Value).ElementAt(o.Participant.Id == Owner ? 0 : 1);
        if (o.Participant.Position != site.Position) return new(new(ActionKind.MoveTo,Target:site.Position));
        if (site.OwnerId is null) return new(new(ActionKind.BuyPlot,Plot:site.Id));
        return new(new(ActionKind.Build,Target:site.Position,BuildingTypeId:"shop"));
    }

    private static void LocalMarket(string file,string output)
    {
        var profile = EconomyProfile.Load(file);
        var map = RunArtifacts.LoadScenario("scenarios/vnext/long-tract-v2.json",profile);
        var balance = VNextBalanceReader.Load("config/vnext/balance.b1.json");
        var game = OrdinaryNewGame.Resolve(map,profile,new(3,Seed:42,StartingIndustry:"food",
            SpecializationRoster:[new(1,"food"),new(2,"dairy"),new(3,"materials"),new(4,"woodworking")]),
            vnextBalance:balance.Balance);
        var engine = new SimulationEngine(game.Scenario);
        var session = new GameSession(engine) { AggregateOnly = _ => { } };
        AutonomousRun.Configure(session,game.Scenario,"scenarios/baseline-controllers.json",
            economics:profile,ordinary:game);
        session.VisitControllers(c =>
        {
            if (c.Actor == Owner || c.Actor == Carrier) ((AlgorithmicController)c).InvestmentStudy = OpenShops;
        });
        var elections = new ResearchElectionPolicy(false,"self",true);
        while (engine.Tick < 5000)
        {
            Step(session,elections,5000);
            if (engine.Tick % 100 != 0) continue;
            var state = engine.Inspect();
            if (state.Enterprises.Any(e => e.OwnerId == Owner && e.Level >= 2)) break;
        }
        var w = engine.Inspect();
        var result = new
        {
            engine.ConfigHash, w.Tick, shops = w.Buildings.Where(b => b.Kind == BuildingKind.Shop).Select(b => b.OwnerId),
            level = w.Enterprises.Single(e => e.OwnerId == Owner).Level,
            offers = w.BuyOffers.Where(l => l.Buyer == Owner).Select(l => new { l.Id,l.CreatedTick,l.ExpiresAtTick,l.ItemId,l.Quantity,l.UnitPriceMinor,l.Status }),
            deliveries = w.DeliveryContracts.Where(d => d.Buyer == Owner).Select(d => new { d.BuyOfferId,d.Supplier,d.CreatedTick,d.ClosedTick,
                d.Status,d.ItemId,d.DeliveredQuantity,d.UnitPriceMinor,d.PaidMinor,d.RefundedMinor,d.FineMinor }),
            imports = engine.EventsSince(0).Where(x => x.ActorId == Owner && x.Type == "ImportPurchased")
                .Select(x => new { x.Tick,x.ItemId,x.Quantity,x.AmountMinor }),
            rejected = session.CommandTape.Select(t => engine.Result(t.Command.CommandId)).Where(r => r?.Status == ResultStatus.Rejected)
                .GroupBy(r => r!.ReasonCode).ToDictionary(g => g.Key,g => g.Count())
        };
        using var stream = new FileStream(output,FileMode.CreateNew);
        JsonSerializer.Serialize(stream,result,SimulationJson.Options);
    }

    public static int Run(string[] args)
    {
        if (args is ["--investment-e54","prepare",var profile,var checkpoint,var seed] &&
            !File.Exists(checkpoint) && ulong.TryParse(seed,out ulong value)) Prepare(profile,checkpoint,value);
        else if (args is ["--investment-e54","supply",var custom,var map,var common,var citySeed] &&
            !File.Exists(common) && ulong.TryParse(citySeed,out ulong cityValue)) Prepare(custom,common,cityValue,map);
        else if (args is ["--investment-e54","run",var save,var output,var choices,var horizon] &&
            choices.Length > 0 && choices.Distinct().Count() == choices.Length && choices.All(c => c is >= 'A' and <= 'H') &&
            int.TryParse(horizon,out int ticks) && ticks is 1000 or 3000 or 5000 or Horizon)
        {
            using var writer = new StreamWriter(new FileStream(output,FileMode.CreateNew));
            foreach (char branch in choices) Continue(save,writer,branch,ticks);
        }
        else if (args is ["--investment-e54","market",var source,var report] && !File.Exists(report)) LocalMarket(source,report);
        else throw new ArgumentException("--investment-e54 prepare PROFILE NEW_SAVE SEED | supply PROFILE MAP NEW_SAVE SEED | run SAVE NEW_JSONL ABCDEFGH TICKS | market PROFILE NEW_JSON");
        return 0;
    }
}
