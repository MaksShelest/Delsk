#:property PublishAot=false
#:project ../../src/Simulation.Hosting/Simulation.Hosting.csproj
using Simulation.Core;
using Simulation.Hosting;

// Две оценки на копиях разрешённого наблюдения. Вторая меняет только
// владельца клетки, поэтому ещё не доказывает цену или успех доставки.
if (args.Length != 1) throw new ArgumentException("Укажите профиль real-v1-8.json");
var profile = EconomyProfile.Load(args[0]);
var balance = VNextBalanceReader.Load("config/vnext/balance.b1.json");
if (profile.Id != RealEconomyV18.ProfileId || profile.VNext?.FullBalanceSha256 != balance.Sha256)
    throw new InvalidDataException("Проверьте профиль и баланс");
ParticipantId actor = new(1);
Console.WriteLine("map,item,public,nodes,batchGate,purchasable,walkable,reachBefore,reachAfter,gained,exampleX,exampleZ,exampleTicks");
foreach (string name in new[] {"compact-valley-i6c8c", "long-tract-v3"})
{
    var map = RunArtifacts.LoadScenario($"scenarios/vnext/{name}.json", profile);
    var game = OrdinaryNewGame.Resolve(map, profile, new(name == "long-tract-v3" ? 5 : 3, "Medium", 42), vnextBalance: balance.Balance);
    var engine = new SimulationEngine(game.Scenario);
    var hash = engine.ComputeStateHash();
    var view = engine.ObserveController(actor, true);
    var fleet = view.Fleet ?? throw new InvalidDataException("Отсутствует автопарк");
    if (view.Map.VehicleControl is null || view.Roads is null || view.Economics?.Industry?.Automation != true)
        throw new InvalidDataException("Проверьте профиль движения");
    foreach (var direction in StartingSpecializations.Directions)
    {
        string item = direction.InputItem;
        var recipe = view.Map.Recipes.Single(r => r.Id == direction.RecipeId);
        var type = view.EquipmentTypes.First(t => t.Accepts(item));
        var machine = fleet.Models.First(m => m.EquipmentTypeId == type.Id && m.EquipmentLevel == 1);
        var min = Math.Max(3 * recipe.Ingredients.Single().Quantity,
                           type.Levels.Single(level => level.Level == 1).ForResource(item).CycleQuantity);
        foreach (bool shared in new[] {true, false})
        {
            var sites = view.Resources.Where(s => s.ItemId == item && s.Public == shared).ToArray();
            int volume = 0, buy = 0, walk = 0, before = 0, after = 0, gained = 0;
            Cell? example = null;
            long? duration = null;
            foreach (var site in sites)
            {
                if (site.Stock - site.Reserved < min) continue;
                volume++;
                if (!ResourceRightsRules.Purchasable(ResourceRightsRules.Applies(view.Economics.ResourceRights),
                        site.Public, site.Owner?.Value, site.Tenant?.Value)) continue;
                buy++;
                if (MovementTiming.TryPersonalTicks(view, view.Participant.Position, site.Position) == null)
                    continue;
                walk++;
                var now = MovementTiming.TryFreightTicks(view, fleet.Dealer, site.Position, machine);
                var projected = view with { Resources = view.Resources.Replace(site, site with { Owner = actor }) };
                var future = MovementTiming.TryFreightTicks(projected, fleet.Dealer, site.Position, machine);
                if (now.HasValue) before++;
                if (future.HasValue) after++;
                if (!now.HasValue && future.HasValue)
                {
                    gained++;
                    if (example is null) { example = site.Position; duration = future; }
                }
            }
            Console.WriteLine($"{name},{item},{(shared ? 1 : 0)},{sites.Length},{volume},{buy},{walk},{before},{after},{gained},{example?.X},{example?.Z},{duration}");
        }
    }
    if (engine.Tick != 0 || hash != engine.ComputeStateHash())
        throw new InvalidOperationException("Изменилось состояние мира");
}
