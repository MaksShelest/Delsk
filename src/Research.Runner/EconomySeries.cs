using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;

// Факторная серия на тех же адаптерах, что и у обычной игры. Без setup, редактора и выдачи опыта.
// Вместо архива всех наблюдений сохраняем счётчики, хеш ленты и конечный хеш мира.
internal sealed class EconomySeries
{
    private sealed class Actor
    {
        public Dictionary<string, long> Metrics { get; private set; } = new();
        public Dictionary<string, long> First { get; } = new();
        public string Goal { get; set; } = "";
        public Cell Position { get; set; }
        public List<object> Evolution { get; } = [];
        internal bool Empty, Hauling;
        internal long Restocked;
        internal string Handling = "";

        public Actor ForReport()
        {
            var a = (Actor)MemberwiseClone();
            a.Metrics = new(Metrics);
            return a;
        }
        public void Add(string key, long n = 1) => Metrics[key] = checked(Metrics.GetValueOrDefault(key) + n);
        public void Mark(string key, long tick) => First.TryAdd(key, tick);
    }
    private readonly Dictionary<long,Actor> actors = [];
    private readonly HashSet<long> lines = [];
    private readonly Dictionary<string,long> price;
    private readonly Dictionary<string,RecipeDefinition> recipes;
    private readonly Dictionary<string,long> harvest = [];
    private readonly Dictionary<string,long> areas = [];
    private readonly int width;
    private string Zone(int x) => width != 120 ? "valley" : x >= 80 ? "east" : x >= 40 ? "middle" : "west";

    private readonly HashSet<string> products;
    private readonly SimulationEngine engine;
    private readonly bool diagnostics;
    private readonly MovementMonitor movement = new();
    private readonly IndustrialMeasurements industrial;
    private readonly LocalTradeEvidence trade = new();
    private bool watch;
    private readonly List<object> delays = [];
    private long sequence;
    private readonly Stopwatch timer = new();
    private readonly List<object> windows = [];
    private readonly Dictionary<long,long> vehicleTicks = [], idleTicks = [], progressAt = [];
    private EconomySeries(SimulationEngine engine, ScenarioDefinition scenario, bool diagnostics)
    {
        this.engine = engine;
        industrial = new(engine, engine.Inspect(), movement: movement);
        this.diagnostics = diagnostics;
        width = scenario.MapWidth;
        recipes = scenario.Recipes.ToDictionary(r => r.Id);
        foreach (var r in engine.ResourceSites())
        {
            string key = Zone(r.Position.X) + "." + r.ItemId;
            areas[key] = areas.GetValueOrDefault(key) + r.Stock;
        }
        price = scenario.Items.ToDictionary(i => i.Id, i => i.BasePriceMinor);
        products = scenario.Recipes.Select(r => r.OutputItem).ToHashSet();
        foreach (var p in scenario.Participants.Where(p => p.Id != 1)) {
            var actor = new Actor { Position = p.Position };
            actor.Metrics["initial"] = p.CashMinor;
            actors.Add(p.Id,actor);
        }
    }

    private void Decision(ControllerTurn turn)
    {
        if (!actors.TryGetValue(turn.Actor.Value, out var a)) return;
        if (turn.Decision.Actions.Length > 0) a.Goal = turn.Decision.Goal;
        foreach (var action in turn.Decision.Actions) a.Add("action." + action.Kind);
        foreach (var result in turn.Feedback.Where(f => f.Status == ResultStatus.Rejected))
            a.Add("reject." + result.ReasonCode);
    }

    private void Sample(WorldView w)
    {
        if (watch)
        {
            movement.Sample(engine);
            foreach (var state in movement.Current)
            {
                if (state.Kind == "Vehicle")
                {
                    vehicleTicks[state.Id] = vehicleTicks.GetValueOrDefault(state.Id)+1;
                    if (state.Target is null) idleTicks[state.Id] = idleTicks.GetValueOrDefault(state.Id)+1;
                }
                if (state.LastProgress == w.Tick) progressAt[state.Owner] = w.Tick;
                if (state.WaitTicks == state.Threshold || state.InCycle && state.WaitTicks is 1 or 2 ||
                    state.LastAttempt == w.Tick && state.WaitTicks > 0 && state.EpisodeAttempts == 1 ||
                    state.Resolution == "Resumed" && state.LastConflict == w.Tick-1 && state.MaxWait >= state.Threshold)
                {
                    if (delays.Count < 256) delays.Add(new { w.Tick, state });
                }
            }
        }
        foreach (var p in w.Participants)
        {
            if (!actors.TryGetValue(p.Id.Value, out var a)) continue;
            if (p.Busy) a.Add("busy");
            if (diagnostics) a.Add("goal." + a.Goal);
            var account = w.Accounts.First(x => x.Id == p.AccountId);
            a.Metrics["cash"] = account.BalanceMinor;
            a.Metrics["peak"] = Math.Max(a.Metrics.GetValueOrDefault("peak"),account.BalanceMinor);
            a.Metrics["free"] = account.AvailableMinor;
            var carrier = w.Inventories.First(x => x.Id == p.InventoryId);
            long distance = Math.Abs(p.Position.X-a.Position.X)+Math.Abs(p.Position.Z-a.Position.Z);
            a.Position = p.Position;
            a.Add("distance",distance);
            if (carrier.OccupiedVolume > 0) a.Add("loadedDistance",distance);
            if (p.Busy && p.Destination is null && a.Handling != "") a.Add("handling." + a.Handling);
            if (p.Destination is null) a.Hauling = false;
            if (p.Destination is not null)
            {
                a.Add("travel");
                if (carrier.OccupiedVolume > 0)
                {
                    a.Add("loadedTravel");
                    if (!a.Hauling)
                    {
                        a.Add("loadedTrips");
                        a.Add("carried",carrier.OccupiedVolume);
                        a.Add("capacity",carrier.Capacity);
                        if (engine.HandcartOf(p.Id)?.Attached == true) a.Add("cartTrips");
                    }
                    a.Hauling = true;
                }
            }
        }
        foreach (var e in w.Enterprises)
        {
            if (!actors.TryGetValue(e.OwnerId.Value, out var a)) continue;
            a.Mark("level." + e.Level,w.Tick);
            var input = w.Inventories.First(i => i.Id == e.InputId);
            var output = w.Inventories.First(i => i.Id == e.OutputId);
            a.Add("stock.input",input.OccupiedVolume);
            a.Add("stock.output",output.OccupiedVolume);
            a.Add("space.input",input.Capacity);
            a.Add("space.output",output.Capacity);
            var ingredients = recipes[e.RecipeId].Ingredients;
            bool empty = ingredients.Any(i => (input.Stock.FirstOrDefault(s => s.ItemId == i.ItemId) is {} stock
                ? stock.Quantity-stock.Reserved : 0) < i.Quantity);
            if (empty)
            {
                a.Add("noNextBatch");
                if (!a.Empty) { a.Add("stockouts"); a.Restocked = w.Tick; }
            }
            else if (a.Empty)
            {
                a.Add("gaps"); a.Add("gapTicks",w.Tick - a.Restocked);
            }
            a.Empty = empty;
            a.Add("plantTicks");
            foreach (var u in e.Workshops)
            {
                lines.Add(u.GroupId.Value);
                a.Add("line." + u.ReasonCode);
                a.Add("staff",u.Staff);
                if (u.ReasonCode == "NoStaff" && w.EmploymentGroups.First(g => g.Id == u.GroupId).ReadinessReason == "NoInputs")
                    a.Add("starvedWithoutStaff");
            }
        }
        foreach (var m in w.Equipment) actors[m.OwnerId.Value].Add("machine." + m.ReasonCode);
        foreach (var l in w.Logistics) actors[l.OwnerId.Value].Add("transport." + (l.Trip?.State ?? l.ReasonCode));
        var events = engine.EventsSince(sequence);
        industrial.Sample(w, events);
        if (watch && diagnostics) trade.Observe(engine, w, events);
        foreach (var e in events)
        {
            sequence = e.Sequence;
            if (e.Type == "ResourceConsumed")
            {
                string key = Zone(int.Parse(e.ReasonCode.Split(',')[0])) + "." + e.ItemId;
                harvest[key] = harvest.GetValueOrDefault(key) + e.Quantity;
            }
            if (e.ActorId is not { } id || !actors.TryGetValue(id.Value,out var a)) continue;
            if (watch && e.Type is "ShopRevenue" or "InstitutionPurchase" or "KitSale" or "DurablePurchase" or "ResidentPurchase" or "MunicipalFood" or "ProductionCompleted" or "CapitalSaleSettled" or "ProvincialOutputPurchased"
                or "DeliveryReceived" or "MovementArrived" or "EquipmentCycleCompleted")
                a.Metrics["last." + e.Type] = w.Tick;
            if (e.Type == "EmploymentAssessed" && lines.Contains(e.EntityId)) a.Add("hire." + e.ReasonCode);
            if (e.Type == "ProductionBatchStarted") a.Add("ingredients",price[e.ItemId] * e.Quantity);
            if (e.Type is "ShopRevenue" or "InstitutionPurchase" or "KitSale" or "DurablePurchase" or "ResidentPurchase" or "MunicipalFood" or "CapitalSaleSettled" or "ProvincialOutputPurchased" or "DeliveryReceived" && e.AmountMinor > 0)
            {
                string kind = products.Contains(e.ItemId) ? "product" : "raw";
                a.Mark(kind,w.Tick);
                a.Add(kind,e.AmountMinor);
                a.Add(kind + "Units",e.Quantity);
                a.Add("paid." + e.ItemId,e.AmountMinor);
            }
            if (e.Type is "HarvestCompleted" or "EquipmentCycleCompleted")
            {
                int x = e.Type == "HarvestCompleted" ? a.Position.X : w.Equipment.First(m => m.Id.Value == e.EntityId).Position.X;
                a.Add(Zone(x)+"."+e.ItemId,e.Quantity);
                a.Add("extracted."+e.ItemId,e.Quantity);
            }
            if (e.Type is "HarvestStarted" or "TransferStarted") a.Handling = e.Type;
            if (e.Type is "HarvestCompleted" or "TransferCompleted" or "TransferStopped" or "HarvestCancelled") a.Handling = "";
            if (e.Type == "ProductionCompleted")
            {
                a.Add("output",e.Quantity);
                a.Mark("resume." + w.Enterprises.First(x => x.OwnerId == id).Level,w.Tick);
            }
            if (e.Type is "StorageConstructionStarted" or "StorageConstructionCompleted" or "EquipmentPlaced"
                or "VehiclePurchased" or "HandcartPurchased" or "ImportPurchased" or "WorkshopModernizationCompleted" or "TransportRouteSet")
                a.Evolution.Add(new { w.Tick,e.Type,e.ItemId,e.Quantity,e.AmountMinor,e.ReasonCode,
                    paid = a.Metrics.GetValueOrDefault("product"), output = a.Metrics.GetValueOrDefault("output"),
                    manual = a.Metrics.GetValueOrDefault("handling.HarvestStarted"), a.Position });

            if (e.Type is "WagesPaid" or "EnergyPaid" && lines.Contains(e.EntityId)) a.Add("lineCost",e.AmountMinor);
            if (diagnostics || e.Type is "MovementArrived" or "ProductionCompleted" or "ProductionBatchStarted"
                or "VehiclePurchased" or "EquipmentCycleCompleted" or "HandcartPurchased" or "ProvincialSupportAccepted")
            {
                a.Add("n." + e.Type);
                a.Mark(e.Type,w.Tick);
                if (e.AmountMinor != 0) a.Add("money." + e.Type,e.AmountMinor);
            }
        }
        if (w.Tick % 1000 == 0)
        {
            var health = watch ? new
            {
                worst = movement.Current.Max(s=>s.MaxWait), current = movement.Current.Max(s=>s.WaitTicks),
                actors = actors.Select(pair => new { pair.Key, pair.Value.Position, pair.Value.Goal,
                    batches = pair.Value.Metrics.GetValueOrDefault("n.ProductionCompleted"),
                    last = pair.Value.Metrics.GetValueOrDefault("last.ProductionCompleted"),
                    lastProgress = progressAt.GetValueOrDefault(pair.Key),
                    paid = pair.Value.Metrics.GetValueOrDefault("product"),
                    cash = pair.Value.Metrics.GetValueOrDefault("cash") }).ToArray()
            } : null;
            // CompletedBatches головного цеха исключает выпуск установленных линий.
            static long Completed(EnterpriseView plant) => plant.Workshops.IsDefaultOrEmpty
                ? plant.CompletedBatches : plant.Workshops.Sum(line => line.CompletedBatches);
            windows.Add(new { w.Tick, ms = timer.ElapsedMilliseconds, w.Population, w.Unemployed,health,
                treasury = w.Accounts.Single(x => x.Kind == "Treasury").BalanceMinor,
                paid = actors.Values.Sum(x => x.Metrics.GetValueOrDefault("product")),
                batches = w.Enterprises.Sum(Completed), levels = w.Enterprises.Select(x => x.Level).ToArray() });
            Console.Error.WriteLine($"{w.Tick} {timer.ElapsedMilliseconds}ms wait={health?.current}/{health?.worst} {string.Join(' ',w.Enterprises.Select(e=>$"{e.OwnerId.Value}:{Completed(e)}/L{e.Level}"))}");
        }
    }

    private static SimulationEngine ReadWorld(string file)
    {
        using var input = File.OpenRead(file);
        using var zip = new GZipStream(input,CompressionMode.Decompress);
        using var output = new MemoryStream();
        byte[] buffer = new byte[8192];
        int bytes;
        while ((bytes=zip.Read(buffer))>0)
        {
            if (output.Length+bytes > CheckpointStore.MaximumDecodedBytes)
                throw new CheckpointException("CheckpointTooLarge");
            output.Write(buffer,0,bytes);
        }
        return SimulationEngine.FromCheckpointJson(new System.Text.UTF8Encoding(false,true).GetString(output.ToArray()));
    }

    // Диагностическая развилка из старого сохранения. Никаких новых команд или решений NPC.
    internal static int ObserveWait(string file,int ticks)
    {
        if (ticks is <1 or >1000) throw new ArgumentOutOfRangeException(nameof(ticks));
        var world = file.EndsWith(".world.json.gz",StringComparison.Ordinal)
            ? ReadWorld(file) : CheckpointStore.Load(file).Session.Engine;
        var monitor = new MovementMonitor();
        long from = world.Tick;
        monitor.Sample(world);
        var start = monitor.Capture();
        var rows = new List<object>();
        for (int i=0;i<ticks && !world.WaitingForBallots && !world.TickLimitReached;i++)
        {
            world.Step();
            monitor.Sample(world);
            foreach (var s in monitor.Current)
                if (s.LastAttempt==world.Tick || s.LastProgress==world.Tick && s.Progress==1 ||
                    s.WaitTicks==s.Threshold || s.WaitTicks==1)
                    rows.Add(new { world.Tick,s.Kind,s.Id,s.Position,s.Next,s.Reason,s.Resolution,s.BlockerId });
        }
        Console.WriteLine(JsonSerializer.Serialize(new { from,start,rows,finish=monitor.Capture(),
            hash=world.ComputeStateHash() },SimulationJson.Options));
        return 0;
    }

    public static int Run(string[] args)
    {
        bool segments = args[0] == "--study-e55";
        bool watch = segments || args[0] == "--study-e53";
        int interval = 0;
        var mode = watch && args.Length >= 7 ? args[6].Split('@',2) : [args.ElementAtOrDefault(6) ?? ""];
        if (!(args.Length == 9 || watch && args.Length == 10 && int.TryParse(args[9],out interval) && interval > 0) || !ulong.TryParse(args[3],out ulong seed) || !int.TryParse(args[4],out int count)
            || !long.TryParse(args[5],out long ticks) || ticks is < 1 or > 100000 || mode[0] is not ("ordinary" or "strategic" or "solo")
            || args[7] is not ("brief" or "detail" or "full") || File.Exists(args[8]))
            throw new ArgumentException("--study-e53 MAP PROFILE SEED NPC TICKS ordinary|strategic|solo[@INDUSTRY,...] brief|detail|full NEW_JSON [CHECKPOINT_INTERVAL]");
        var profile = EconomyProfile.Load(args[2]);
        var balance = VNextBalanceReader.Load("config/vnext/balance.b1.json");
        if (!balance.IsValid || profile.VNext?.FullBalanceSha256 != balance.Sha256) throw new ArgumentException("Balance mismatch");
        var map = RunArtifacts.LoadScenario(args[1], profile);
        var roster = mode.Length == 1 ? null : mode[1]!.Split(',')
            .Prepend("woodworking").Select((industry,i) => new StartingSpecializationAssignment(i+1,industry)).ToArray();
        if (roster is not null && roster.Length != count+1) throw new ArgumentException("Expected one industry per NPC");
        var game = OrdinaryNewGame.Resolve(map,profile,new(count,Seed:seed,StartingIndustry:"woodworking",
            SpecializationRoster:roster,NpcProductionPolicy:mode[0] == "strategic" ? OrdinaryGameOptions.StrategicMedium : null),vnextBalance:balance.Balance);
        var engine = new SimulationEngine(game.Scenario);
        var series = new EconomySeries(engine,game.Scenario,args[7] != "brief");
        series.watch = watch;
        var session = new GameSession(engine) { AggregateOnly = args[7] == "full" ? null : series.Sample };
        if (args[7] == "full") session.StateSampled += series.Sample;
        session.ControllerDecided += series.Decision;
        // Контроль с одним предпринимателем. Состав города и денежная масса не меняются.
        AutonomousRun.Configure(session,game.Scenario,"scenarios/baseline-controllers.json",
            decorate: mode[0] == "solo" ? c => c.Actor.Value == 2 ? c : new SelfBallotController(c.Actor) : null,
            economics:profile,selfBallots:!watch,ordinary:game);
        var elections = new ResearchElectionPolicy(false,"self",true);
        using var trace = interval == 0 ? null : new StreamWriter(new FileStream(args[8]+".jsonl",FileMode.CreateNew));
        if (trace is not null) session.ControllerDecided += t =>
        {
            var o = t.Observation;
            trace.WriteLine(JsonSerializer.Serialize(new { t.Tick, id = t.Actor.Value, o.Participant.Position,
                t.Decision.Goal,t.Decision.Reason, actions=t.Decision.Actions.Select(a => new
                { a.Kind,a.ItemId,a.Quantity,a.Source,a.Destination,a.Target,a.VehicleId }), t.Feedback,
                input=o.Enterprises.Select(e => e.InputId), equipment=o.Equipment.Select(e => new { e.Id, e.StorageId, e.ReasonCode }),
                stock=o.Inventories.Where(i=>i.OccupiedVolume>0).Select(i=> new { i.Id,i.Stock }) },SimulationJson.Options));
        };
        var times = new Dictionary<string,long>();
        if (series.diagnostics)
        {
            long start = Stopwatch.GetTimestamp();
            void Charge(string name)
            {
                long now = Stopwatch.GetTimestamp();
                times[name] = times.GetValueOrDefault(name) + now - start;
                start = now;
            }
            engine.ObservationBoundary += (name,id) => Charge("view." + name);
            engine.StepPhaseBoundary += phase => Charge("phase." + phase);
            engine.InvariantBoundary += name => Charge(name);
            session.VisitControllers(c =>
            {
                if (c is not Agents.Algorithmic.AlgorithmicController policy) return;
                policy.ResearchObserver = d =>
                {
                    if (d.Stage is not ("Investment" or "Review" or "Stock" or "NotGenerated" or "Appraise")) return;
                    var a = series.actors[d.Actor];
                    string k = d.Stage + "." + d.Goal + "." + d.Reason;
                    a.Add(k);
                    if (d.Stage == "Investment") a.Evolution.Add(new { d.Tick,d.Goal,d.Reason,d.Actual,d.Required });
                    if (d.Stage == "Stock") { a.Add("stockSamples"); a.Add("stockRequired",d.Required ?? 0); a.Add("stockActual",d.Actual ?? 0); }
                    if (d.Actual is {} n) a.Metrics["actual." + k] = n;
                    if (d.Required is {} m) a.Metrics["target." + k] = m;
                };
            });
        }
        TimeSpan cpu = Process.GetCurrentProcess().TotalProcessorTime;
        series.timer.Start();
        while (engine.Tick < ticks)
        {
            session.Step();
            if (watch)
            {
                elections.ResolveBoundary(session,new(1),ticks,false);
                if (interval > 0 && engine.Tick % interval == 0)
                {
                    trace!.Flush();
                    var file = args[8]+"."+engine.Tick;
                    if (args[7] == "full") CheckpointStore.Save(session,file+".checkpoint");
                    else
                    {
                        // В агрегатном режиме нет истории решений для продолжения сессии.
                        // Пишем самостоятельный снимок Core для проверки уже начатых поездок.
                        using var stream = File.Create(file+".world.json.gz");
                        using var zip = new GZipStream(stream,CompressionLevel.Fastest);
                        zip.Write(System.Text.Encoding.UTF8.GetBytes(engine.CreateCheckpointJson()));
                    }
                    File.WriteAllBytes(file+".motion",JsonSerializer.SerializeToUtf8Bytes(series.movement.Capture(),SimulationJson.Options));
                }
            }
            else if (engine.WaitingForBallots && !session.PumpVoting()) throw new InvalidOperationException("Voting stalled");
            if (segments && engine.Tick < ticks && engine.Tick % 10000 == 0)
            {
                // Каждый срез проверяется независимо. Мир и контроллеры продолжают тот же прогон.
                series.timer.Stop();
                var start = Process.GetCurrentProcess().TotalProcessorTime;
                WriteResult(args[8]+"."+engine.Tick+".json");
                cpu += Process.GetCurrentProcess().TotalProcessorTime - start;
                series.timer.Start();
            }
        }
        series.timer.Stop();
        WriteResult(args[8]);
        return 0;

        void WriteResult(string file)
        {
            var actors = series.actors.ToDictionary(p=>p.Key,p=>p.Value.ForReport());
            var w = engine.Inspect();
            var ledger = engine.Ledger();
            foreach (var p in w.Participants.Where(p => p.Id.Value != 1))
            {
                var a = actors[p.Id.Value];
                foreach (var r in ledger)
                {
                    string reason = r.Reason.Split(':')[0];
                    if (r.DebitAccount == p.AccountId) { a.Add("out."+reason,r.AmountMinor); a.Add("out",r.AmountMinor); }
                    if (r.CreditAccount == p.AccountId) { a.Add("in."+reason,r.AmountMinor); a.Add("in",r.AmountMinor); }
                }
                if (a.Metrics["initial"] + a.Metrics.GetValueOrDefault("in") - a.Metrics.GetValueOrDefault("out") != a.Metrics["cash"])
                    throw new InvalidOperationException("Ledger mismatch");
            }
            var result = new
            {
                seed, count, ticks=engine.Tick, mode = args[6], recording = args[7], map = map.Id, profile = profile.Id,
                profileSha = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(args[2]))),
                w.ConfigHash, hash = engine.ComputeStateHash(),
                commands = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(session.CommandTape,SimulationJson.Options))),
                cpuMs = (long)(Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds,
                ms = series.timer.ElapsedMilliseconds, peakMiB = Process.GetCurrentProcess().PeakWorkingSet64 / 1048576,
                movement = watch ? series.movement.Capture() : null, series.delays,series.idleTicks,series.vehicleTicks,
                start = game.Scenario.Participants.Select(p=>new{p.Id,p.Position}),
                industrial = series.industrial.History,
                trade = watch && series.diagnostics ? series.trade : null,
                ledgerReview = watch ? CityLedgerReview.Review(game.Scenario,engine,w,ledger) : null,
                series.windows, phaseMs = times.OrderByDescending(x => x.Value).Take(15).ToDictionary(x => x.Key,x => x.Value*1000/Stopwatch.Frequency), game.Scenario.StartingSpecializationRoster, actors,
                xp = series.actors.Keys.SelectMany(id => engine.DevelopmentOf(new(id))!.Experience),
                w.Enterprises, w.Equipment, w.Logistics,
                w.Participants,w.Flows,series.harvest,series.areas, electionResults = w.Elections.Results,
                remaining = engine.ResourceSites().GroupBy(r => series.Zone(r.Position.X)+"."+r.ItemId)
                    .ToDictionary(g => g.Key,g => g.Sum(r => r.Stock)),
                capital = series.actors.Keys.Select(id => engine.CapitalOf(new(id))),
                w.DeliveryContracts, w.MarketAllocations,

                plans = session.ControllerStates.Where(c => c.Actor.Value != 1 && c.Kind != SelfBallotController.Kind)
                    .Select(c => JsonSerializer.Deserialize<Agents.Algorithmic.AlgorithmState>(c.StateJson,SimulationJson.Options)?.Business), stock = w.Inventories.Where(i => i.Stock.Length > 0),
                w.InitialMoneyMinor,w.ExternalMoneyInMinor,w.ExternalMoneyOutMinor,w.Accounts,w.Population,w.Unemployed
            };
            // Неполный файл не должен выглядеть завершённым запуском.
            using (var output = new FileStream(file+".partial",FileMode.CreateNew))
                JsonSerializer.Serialize(output,result,SimulationJson.Options);
            File.Move(file+".partial",file);
        }
    }
}
