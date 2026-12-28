using Simulation.Core;

namespace Simulation.Hosting;

// P5 наследует правила города P4. Сохранение полностью содержит разрешённые
// параметры, включая производные рецепты, цены импорта и транспорт.
public static class BalancedCityEconomy
{
    public const string ProfileId = "real-economy-v1-19";

    internal static readonly VehicleModel SmallVan = new("sputnik_mini","Спутник Мини",60,36,19000,25);
    internal static BillingRules VanBilling(BillingRules rules) =>
        rules with { ClassFactors=rules.ClassFactors.Add(SmallVan.Id,8000) };

    private static long Volume(string item, long original) => item switch
    {
        "wood" => 6, "stone" or "iron_ore" or "cement" or "bauxite" => 4,
        "copper_ore" or "limestone" or "bitumen" or "plank" or "copper" or "oil" or "aluminum" => 3,
        "steel" or "steel_sheet" or "glass" => 5,
        "gravel" or "wire" or "coal" or "plastic" or "spare" => 2,
        "beam" or "concrete" or "asphalt" => 7, "furniture" => 16,
        "window" or "motor" => 11, "conveyor" => 26, "drive" => 10,
        _ => original
    };

    private static RecipeTiming Pace(RecipeTiming r)
    {
        int percent = r.Id == "make_spare" ? 100 :
            r.Ticks switch { <=10 => 200, <=15 => 170, <=22 => 125, _ => 100 };
        return r with { Ticks = (r.Ticks * percent + 50) / 100 };
    }

    internal static DevelopmentIndustry Practice(DevelopmentIndustry i) => i with
    {
        PracticeThroughLevel = i.Id switch { "electronics" => 4, "machinery" => 3, _ => 0 },
        Products = [..i.Products.Select(p=>p with { XpPerUnit = p.ItemId switch
        {
            "chip" => 67, "board" => 250, "controller" => 2000,
            "motor" => 334, "conveyor" => 1500, _ => p.XpPerUnit
        }})]
    };

    public static EconomyProfile Create(EconomyProfile control)
    {
        var basis = GrowingCityEconomy.Create(control);
        var world = basis.World;
        var rules = world.Rules;
        var shops = rules.Workshops!;
        var fleet = rules.Fleet!;
        var dev = rules.Development!;
        var industry = rules.Industry!;
        var supply = industry.Supply!;
        var city = industry.City!;
        var policy = city.Policy!;
        var exchange = policy.Exchange!;
        var schedule = shops.Schedule.Select(Pace).ToArray();
        RecipeDefinition Prepare(RecipeDefinition r)
        {
            if (schedule.FirstOrDefault(x=>x.Id==r.Id) is not {} timing) return r;
            int staff = Math.Max(1, (int)((r.RequiredStaff*r.FullStaffTicks+timing.Ticks/2)/timing.Ticks));
            return r with
            {
                RequiredStaff = staff, MinimumStaff = (staff+4)/5,
                Inputs = r.Id=="make_electronics" ? [new("board",1),new("controller",1),new("plastic",1)] : r.Inputs
            };
        }
        var variant = VNextLabEconomyProfile.ResolveCustom(basis with
        {
            Id = ProfileId, VNext = null,
            World = world with
            {
                Items = [..world.Items.Select(i=>i with
                {
                    UnitVolume = Volume(i.Id,i.UnitVolume),
                    BasePriceMinor = i.Id=="electronics" ? 18500 : i.BasePriceMinor
                })],
                Recipes = [..world.Recipes.Select(Prepare)],
                // В лавке I должны поместиться десять брёвен улучшения и остаток полки.
                BuildingTypes = [..world.BuildingTypes.Select(b=>b with
                {
                    Levels=[..b.Levels.Select(l=>l.Level!=1 ? l : b.Id switch
                    {
                        "machinery" => l with { PriceMinor=30000 },
                        "electronics" => l with { PriceMinor=70000 },
                        _ => b.Kind==BuildingKind.Shop ? l with { InputCapacity=75 } : l
                    })]
                })],
                Rules = rules with
                {
                    Workshops = shops with { IndustrialPace=5, Schedule=[..schedule] },
                    Development = dev with { Industries=[..dev.Industries.Select(Practice)] },
                    StartingSpecializations = rules.StartingSpecializations! with
                    { Opening=rules.StartingSpecializations!.Opening! with { StallVolume=75 } },
                    Storage = rules.Storage! with { GroundCapacity=180 },
                    Billing = VanBilling(rules.Billing!),
                    Fleet = fleet with { Models=[..fleet.Models,SmallVan] },
                    Industry = industry with
                    {
                        Supply = supply with { Living = supply.Living! with { ProchipMinor=87500,DriveMinor=57500 } },
                        City = city with { Policy = policy with { Exchange = exchange with
                        {
                            Parts = [new("prochip",2,110000),new("drive",3,70000)],
                            BudgetMinor = 700000
                        }}}
                    }
                }
            }
        });
        return variant with { VNext=basis.VNext! with
        {
            ProjectionPayloadSha256=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(variant)),
            ActiveCapabilities=[..basis.VNext.ActiveCapabilities,ProfileId]
        }};
    }
}
