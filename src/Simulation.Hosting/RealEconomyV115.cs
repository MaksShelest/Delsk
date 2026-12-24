using System.Text.Json;
using Simulation.Core;

namespace Simulation.Hosting;

public static class RealEconomyV115
{
    public const string ProfileId = "real-economy-v1-15";
    private sealed record Formula(string Id, Dictionary<string,long> Inputs, long Output,
        int ServiceTicks, int Ticks, int AdvancedPercent);
    private sealed record Catalog(Dictionary<string,long> Prices, Formula[] Recipes);

    private static Catalog LoadCatalog()
    {
        using var file = typeof(RealEconomyV115).Assembly.GetManifestResourceStream("Delsk.economy.1.15.json")!;
        return JsonSerializer.Deserialize<Catalog>(file, SimulationJson.Options)!;
    }

    public static IReadOnlyDictionary<string,long> ComparablePrices() => LoadCatalog().Prices;

    public static EconomyProfile Create(EconomyProfile control)
    {
        var baseline = RealEconomyV114.Create(control);
        var world = baseline.World;
        var rules = world.Rules;
        var content = rules.ProductionContent!;
        var development = rules.Development!;
        var data = LoadCatalog();
        var formulas = data.Recipes.ToDictionary(x => x.Id);
        var recipes = world.Recipes.ToList();
        var versions = content.Versions.ToList();
        var industries = development.Industries.ToArray();
        var buildings = world.BuildingTypes.ToArray();

        // У альтернативной тары те же требования к станку и технологии, что у деревянной.
        foreach (var (id, industry) in new[] { ("glass_box","materials"), ("plastic_box","chemical") })
        {
            int b = Array.FindIndex(buildings, x => x.Id == industry);
            int i = Array.FindIndex(industries, x => x.Id == industry);
            foreach (var link in content.Versions.Where(x => x.BaseRecipe == "make_box"))
            {
                string key = id + link.RecipeId[link.BaseRecipe.Length..];
                recipes.Add(world.Recipes.Single(x => x.Id == link.RecipeId) with { Id = key });
                versions.Add(link with { BaseRecipe = id, RecipeId = key });
                var source = development.Industries.Single(x => x.Id == "woodworking").Products.Single(x => x.RecipeId == link.RecipeId);
                industries[i] = industries[i] with { Products = industries[i].Products.Add(source with { RecipeId = key }) };
                buildings[b] = buildings[b] with { Levels = [..buildings[b].Levels.Select(l => l.Level < link.TechnologyLevel
                    ? l : l with { AdditionalRecipeIds = [..l.AdditionalRecipeIds, key] })] };
            }
        }

        var policy = new CityPolicy([45,25,8,8,0,10,4], [new("furniture",4),new("electronics",3),new("window",4)],
            [25,20,20,15,10,10], [90,80,70,55,35,0], [30,20,10,5,0,-10]);
        var market = new ConsumerRules([
            new("bread",14),new("milk",6),new("cheese",2,2),new("pastry",2,2),new("curd",1,3),new("cream",1,3),
            new("furniture",1,11),new("box",2,6),new("plank",2,6),new("wood",2,6),new("cement",2,6),
            new("glass",1,11),new("window",1,22),new("electronics",1,22),new("spare",1,11)
        ], 10) { Windows = new() };
        var industryRules = rules.Industry! with
        {
            RemotePercent = 35, OfficePercent = 2, UtilityPercent = 2, SocialPercent = 2, AidPerThousand = 0, Packaging = false,
            City = rules.Industry.City! with { Policy = policy, Consumer = market }
        };
        var profile = VNextLabEconomyProfile.ResolveCustom(baseline with
        {
            Id = ProfileId, VNext = null, World = world with
            {
                Population = 20, Labor = world.Labor with { MaximumPopulation = 40 },
                // При новых ценах четыре стартовых комплекта не помещаются в бюджет 14000.
                CapitalDemand = world.CapitalDemand with
                {
                    Allocation = world.CapitalDemand.Allocation! with { StarterOrderQuantity = 3 }
                },
                Items = [..world.Items.Select(x => x with { BasePriceMinor = data.Prices[x.Id] })],
                BuildingTypes = buildings,
                Recipes = [..recipes.Select(r => !formulas.TryGetValue(r.Id, out var f) ? r : r with
                {
                    BaseFullStaffTicks = f.ServiceTicks, OutputQuantity = f.Output,
                    Inputs = [..f.Inputs.Select(p => new MaterialCost(p.Key,p.Value))]
                })],
                Rules = rules with
                {
                    Industry = industryRules, Development = development with { Industries = [..industries] },
                    ProductionContent = content with { Versions = [..versions] },
                    Workshops = rules.Workshops! with
                    {
                        WagePercent = 105,
                        Schedule = [..data.Recipes.Select(x => new RecipeTiming(x.Id, x.Ticks, x.AdvancedPercent))]
                    }
                }
            }
        });
        return profile with { VNext = baseline.VNext! with
        {
            ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities = [..baseline.VNext.ActiveCapabilities, ProfileId]
        }};
    }
}
