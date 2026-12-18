// Отдельный повтор городского мира без штатного профилировщика. Сверяем обе контрольные суммы.
using Simulation.Core;
using Simulation.Hosting;
using System.Text.Json;

if (args.Length != 1) throw new ArgumentException("Укажите каталог данных worlds.py");
string root = args[0];
var dir = Path.Combine(root, "M2");
var profile = EconomyProfile.Load(Path.Combine(root,"profiles","real-v1-8.json"));
var map = RunArtifacts.LoadScenario("scenarios/vnext/long-tract-v3.json",profile);
var balance = VNextBalanceReader.Load("config/vnext/balance.b1.json");
if (!balance.IsValid || profile.VNext?.FullBalanceSha256 != balance.Sha256) throw new InvalidDataException();
var game = OrdinaryNewGame.Resolve(map,profile,OrdinaryGameOptions.Read(File.ReadAllText(Path.Combine(dir,"game.json"))),
    vnextBalance:balance.Balance);
var config = game.Scenario;
var engine = new SimulationEngine(config);
var session = new GameSession(engine);
AutonomousRun.Configure(session,config,"scenarios/baseline-controllers.json",economics:profile,ordinary:game,algorithmicHuman:true);
session.UseCompactControllerHistory();
var voter = new ParticipantId(game.HumanActorId);
var items = config.Items.ToDictionary(i => i.Id);
var recipes = config.Recipes.ToDictionary(r => r.Id);
var workshopRules = config.Economy!.Workshops!;
var industry = config.Economy.Industry!;
var lastPositions = new Dictionary<long,Cell>();
var predicted = new HashSet<long>();
long checkedItems = 0, checkedAccounts = 0;
using var details = new StreamWriter(Path.Combine(dir,"lines.csv"));
using var routes = new StreamWriter(Path.Combine(dir,"routes.csv"));
using var plans = new StreamWriter(Path.Combine(dir,"plans.jsonl"));
details.WriteLine("tick,actor,enterprise,line,recipe,enabled,reason,batch,staff,minStaff,ingredient,need,stock,atMachine,stationary,full,orderPrice,netBatch,route,driver,state,moved,cargo,busy,carrying,outputRoom");
routes.WriteLine("tick,actor,route,vehicle,state,stop,operation,cycles,driver,x,z,volume,capacity,started,waitingSince,urgentTotal,handled");
session.StateSampled += Observe;
const int end = 7000;
while (engine.Tick < end)
{
    session.Step();
    // Те же команды голоса игрока, что у ResearchElectionPolicy с self.
    if (engine.WaitingForBallots)
    {
        var vote = engine.Observe(voter).Elections.Voting!;
        if (vote.Awaiting.Contains(voter))
            session.Send(voter,new(ActionKind.SetVoteChoice,Election:vote.Election,Candidate:vote.RequiredCandidate ?? voter));
        if (!session.PumpVoting()) throw new InvalidOperationException("Ожидание голосов");
    }
    if (engine.PoliticalMode==ElectionMode.Victory) throw new InvalidOperationException("Проверка рассчитана на M2 без победителя");
    if (engine.Tick%1000==0) Console.WriteLine(engine.Tick);
}
string stateHash = engine.ComputeStateHash(), controllerStateHash = session.ComputeControllerStateHash();
using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir,"run","summary.json")));
var summary = report.RootElement;
if (summary.GetProperty("stateHash").GetString() != stateHash ||
    summary.GetProperty("controllerStateHash").GetString() != controllerStateHash)
    throw new InvalidDataException($"Расхождение повторного мира {stateHash} {controllerStateHash}");
File.WriteAllText(Path.Combine(dir,"repeat.json"), JsonSerializer.Serialize(new
    { stateHash,controllerStateHash,ticks=engine.Tick,checkedItems,checkedAccounts }, SimulationJson.Options));

static long Free(InventoryView store, string item) =>
    store.Stock.Where(s=>s.ItemId==item).Sum(s=>s.Quantity-s.Reserved);
static long Room(InventoryView store) => store.Capacity-store.OccupiedVolume-store.ReservedCapacity;

void Observe(WorldView world)
{
    // Отдельная сверка по открытым проекциям. Товар в резерве уже включён в Quantity.
    if (world.Accounts.Sum(a=>a.BalanceMinor) != world.InitialMoneyMinor+world.ExternalMoneyInMinor-world.ExternalMoneyOutMinor ||
        world.Accounts.Any(a=>a.AvailableMinor<0 || a.ReservedMinor<0)) throw new InvalidDataException($"Деньги {world.Tick}");
    checkedAccounts += world.Accounts.Length;
    var physical = new Dictionary<string,long>();
    foreach (var store in world.Inventories)
    {
        foreach (var part in store.Stock)
        {
            if (part.Reserved < 0 || part.Reserved > part.Quantity) throw new InvalidDataException($"Резерв {world.Tick}");
            physical[part.ItemId] = physical.GetValueOrDefault(part.ItemId)+part.Quantity;
        }
        foreach (var part in store.Overflow ?? [])
            physical[part.ItemId] = physical.GetValueOrDefault(part.ItemId)+part.Quantity;
    }
    foreach (var f in world.Flows)
    {
        long sources = f.Initial+f.Harvested+f.Produced+f.Imported+f.ProvincialSupplied+f.ConstructionRecovered;
        long sinks = f.RecipeInput+f.ConstructionInput+f.FinalUse+f.Exported+f.Lost;
        if (physical.GetValueOrDefault(f.ItemId)+sinks != sources) throw new InvalidDataException($"{world.Tick} {f.ItemId}");
        checkedItems++;
    }
    var stores = world.Inventories.ToDictionary(i=>i.Id);
    var groups = world.EmploymentGroups.ToDictionary(g=>g.Id);
    var live = new List<(RouteRun Run,int Driver,InventoryView Hold,bool Moved)>();
    foreach (var system in world.Logistics.Where(l=>l.VehicleId>0))
    {
        var cargo = stores[system.CargoInventory];
        bool moved = lastPositions.TryGetValue(system.VehicleId,out var prev) && prev!=cargo.Position;
        lastPositions[system.VehicleId] = cargo.Position;
        if (engine.ActiveRoute(system.VehicleId) is not {} run) continue;
        int driver = groups[system.GroupId].Headcount;
        live.Add((run,driver,cargo,moved));
        routes.WriteLine($"{world.Tick},{run.Owner},{run.Id},{run.Vehicle},{run.State},{run.Stop},{run.Operation},{run.Cycles},{driver},{cargo.Position.X},{cargo.Position.Z},{cargo.OccupiedVolume},{cargo.Capacity},{run.Started},{run.WaitingSince},{run.EmergencyTrips},{run.Handled}");
        if (predicted.Add(run.Id))
        {
            // Оценки по опубликованной геометрии на первом наблюдаемом тике назначения.
            var o = engine.ObserveController(new(run.Owner),true);
            var vehicle = o.Fleet!.Vehicles.Single(v=>v.Vehicle.Id==system.VehicleId);
            var at = stores[world.Enterprises.Single(e=>e.Id==system.EnterpriseId).InputId].Position;
            var legs = new List<object>();
            foreach (var stop in run.Plan.Stops)
            {
                var store = stop.Actions[0].Inventory;
                var to = store == 0 ? o.ProductionContent!.Terminal : stores[new(store)].Position;
                legs.Add(new {from=at,to,personal=MovementTiming.TryPersonalTicks(o,at,to),
                    truck=MovementTiming.TryFreightTicks(o,at,to,vehicle.Model)});
                at=to;
            }
            plans.WriteLine(JsonSerializer.Serialize(new {world.Tick,run.Id,run.Plan,model=vehicle.Model.Id,
                capacity=cargo.Capacity,rate=o.Fleet.LoadingRate(vehicle.Model,vehicle.Vehicle.HandlingLevel),legs},SimulationJson.Options));
        }
    }
    foreach (var e in world.Enterprises)
    {
        var owner = world.Participants.Single(p=>p.Id==e.OwnerId);
        bool carrying = owner.Destination!=null && (stores[owner.InventoryId].OccupiedVolume>0 ||
            engine.InspectFleet()!.Vehicles.Any(v=>v.Driver==owner.Id.Value&&stores[v.CargoInventory].OccupiedVolume>0));
        foreach (var u in e.Workshops)
        {
            var r = recipes[u.RecipeId];
            long price = world.CapitalOffers.Where(a=>a.ItemId==r.OutputItem && a.RemainingQuantity>=r.OutputQuantity &&
                    (a.ExpiresAtTick==null || a.ExpiresAtTick>world.Tick)).Select(a=>a.UnitPriceMinor).DefaultIfEmpty().Max();
            long gross = price*r.OutputQuantity;
            long value = gross-industry.TaxOn(gross).Tax-r.EnergyPerBatchMinor
                -WorkshopRules.Payroll(workshopRules,groups[u.GroupId].WageMinor,r.FullStaffTicks*r.RequiredStaff)
                -r.Ingredients.Sum(i=>i.Quantity*items[i.ItemId].BasePriceMinor);
            var part = r.Ingredients.FirstOrDefault(i=>Free(stores[e.InputId],i.ItemId)<i.Quantity) ?? r.Ingredients[0];
            string item = part.ItemId;
            var machines = world.Equipment.Where(m=>m.OwnerId==e.OwnerId && m.Deployed==true &&
                Free(stores[m.StorageId],item)>0).ToArray();
            long total = machines.Sum(m=>Free(stores[m.StorageId],item));
            long available = machines.Where(m=>m.Motion==null && m.PersonalJobId==0).Sum(m=>Free(stores[m.StorageId],item));
            var vehicle = live.FirstOrDefault(l=>l.Run.Owner==e.OwnerId.Value && l.Run.Plan.Stops.Any(s=>
                s.Actions.Any(a=>!a.Load && a.Item==item && a.Inventory==e.InputId.Value)));
            long moving = vehicle.Run==null ? 0 : Free(vehicle.Hold,item);
            bool full = machines.Any(m=>m.ReasonCode=="NoOutputSpace");
            long space = Room(stores[e.OutputId])-r.OutputQuantity*items[r.OutputItem].UnitVolume;
            details.WriteLine($"{world.Tick},{owner.Id.Value},{e.Id.Value},{u.Id},{u.RecipeId},{u.Enabled},{u.ReasonCode},{u.BatchId},{u.Staff},{r.MinimumStaff},{item},{part.Quantity},{Free(stores[e.InputId],item)},{total},{available},{full},{price},{value},{vehicle.Run?.Id},{vehicle.Driver},{vehicle.Run?.State},{vehicle.Moved},{moving},{owner.Busy},{carrying},{space}");
        }
    }
}
