using Simulation.Core;
using Simulation.Hosting;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

if (args is not ([_] or [_, "--assert-fixed"])) throw new ArgumentException("Укажите новый каталог [--assert-fixed].");
if (Directory.Exists(args[0])) throw new IOException("Сохраните предыдущую попытку и укажите новый каталог.");
Directory.CreateDirectory(args[0]);
string path = Path.Combine(args[0], "probe.save");
string? published = null;
bool failure = false;
var profile = EconomyCatalog.ForNewGame(EconomyProfile.Load("config/vnext/economy.i4-mobile-equipment.json"), 9);
var map = RunArtifacts.LoadScenario("scenarios/vnext/long-tract-v3.json", profile);
var d = OrdinaryNewGame.Resolve(map, profile, new(3, Seed:42, StartingIndustry:"food"),
    vnextBalance: VNextBalanceReader.Load("config/vnext/balance.b1.json").Balance).Scenario;
// Подготовленная фабрика по образцу FreeTradeTests.City. В начальном состоянии нет машины и товара.
var lot = d.Layout!.IndustrialLots[8];
var home = IndustrialParcels.TryFrame(lot)!.Value.Anchor;
var scene = d with
{
    Participants = [..d.Participants.Select((p,n) => p with { CashMinor = n==0 ? 500000 : p.CashMinor, Position = new(100+n,6) })],
    Plots = [..d.Plots!.Select(p => lot.Cells.Contains(p.Position) ? p with { OwnerId = 1 } : p)],
    Buildings = [..d.Buildings!,new(8,1,home,"machinery",Enabled:false)]
};
var game = new GameSession(new SimulationEngine(scene));
var engine = game.Engine;
var log = new List<object>();
void Send(GameAction action, bool permitRefusal = false)
{
    string id = game.Send(new(1), action);
    game.Step();
    var result = engine.Result(id)!;
    if (!permitRefusal && result.Status != ResultStatus.Accepted)
        throw new Exception($"{engine.Tick} {action.Kind} {result.ReasonCode}");
    log.Add(new { engine.Tick, action=action.Kind.ToString(), result=result.Status.ToString(), result.ReasonCode });
}
void Move(Cell position)
{
    if (engine.Observe(new(1)).Participant.Position == position) return;
    Send(new(ActionKind.MoveTo,Target:position));
    while (engine.Observe(new(1)).Participant.Busy && engine.Tick < 250) game.Step();
    if (engine.Observe(new(1)).Participant.Position != position) throw new Exception("Позиция не достигнута");
}
void Snapshot(GameSession subject, string phase, bool control)
{
    var engine = subject.Engine;
    engine.ValidateInvariants();
    var state = engine.ComputeStateHash();
    var save = CheckpointStore.Encode(subject);
    string status = "ok";
    try
    {
        if (CheckpointStore.Decode(save).Engine.ComputeStateHash() != state) throw new Exception("Несовпадение состояний");
    }
    catch (Exception ex) when (!control && ex.Message == "InvalidRoute")
    {
        status = ex.GetType().FullName + " " + ex.Message;
    }
    string disk = "ok";
    try
    {
        CheckpointStore.Save(subject,path);
        published = state;
    }
    catch (Exception ex) when (!control && ex.Message == "InvalidRoute")
    {
        disk = ex.GetType().FullName + " " + ex.Message;
    }
    var read = CheckpointStore.Load(path).Session.Engine;
    if (read.ComputeStateHash() != published) throw new Exception("Сохранённый файл не соответствует опубликованному миру");
    failure |= status != "ok" || disk != "ok";
    var recipe = engine.Observe(new(1)).OwnEnterprises.Single().RecipeId;
    log.Add(new { engine.Tick, phase, recipe, state, status, disk, diskTick=read.Tick, sha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(save))) });
}
Move(engine.FleetOf(new(1))!.Dealer);
var truck = engine.FleetOf(new(1))!.Stock.First(v=>v.ModelId=="sputnik20").Id;
Send(new(ActionKind.BuyVehicle, VehicleId:truck));
game.AdvanceTo(engine.Tick+5);
Send(new(ActionKind.AssignVehicle,Enterprise:new(8),VehicleId:truck));
Move(new(99,6));
Send(new(ActionKind.BuyImport,ItemId:"wire",Quantity:2));
var source = engine.ProductionContentOf(new(1))!.Pickup!.Value.Value;
var destination = engine.Observe(new(1)).OwnEnterprises.Single().InputId.Value;
var route = new Itinerary("Провод",[new([new(source,"wire",true)]), new([new(destination,"wire",false)])]);
Send(new(ActionKind.SetItinerary,VehicleId:truck,Route:route));
Send(new(ActionKind.SetItinerary,VehicleId:truck,Enabled:false));
Snapshot(game,"paused",true);
// Из того же состояния проверяем следующий такт без изменения рецепта.
var copy = CheckpointStore.Load(path).Session;
copy.Step();
Snapshot(copy,"unchanged",true);
Send(new(ActionKind.SetRecipe,Enterprise:new(8),RecipeId:"make_spare"),permitRefusal:true);
Snapshot(game,"recipeChange",false);
if (engine.ActiveRoute(truck) != null)
{
    Send(new(ActionKind.SetItinerary,VehicleId:truck,Repeat:true));
    Snapshot(game,"routeCancelled",true);
}
string report = Path.Combine(args[0], "probe.json");
File.WriteAllText(report, JsonSerializer.Serialize(new {profile = profile.Id, scene.Seed, engine.ConfigHash,
    scene.Id, truck, source, destination, steps=engine.Tick+1, failure, log}, new JsonSerializerOptions{WriteIndented=true}) + "\n");
Console.WriteLine(failure ? "Нарушена восстанавливаемость. Сведения в probe.json." : "Все состояния восстановлены.");
return failure && args.Length == 2 ? 1 : 0;
