using Simulation.Core;

namespace Simulation.Hosting;

public static class IndustrialEconomy
{
    public const string ProfileId = "real-economy-v1-17";

    // Время до применения коэффициента здания. Мелкие серии ориентированы на
    // частоту подвоза, сборочные операции — на число компонентов и размер партии.
    private static int Cycle(RecipeTiming r, int pace) => pace switch
    {
        1 => (3*r.Ticks+1)/2, 2 => 2*r.Ticks, 3 => 3*r.Ticks,
        4 => r.Id switch
        {
            "saw_planks" => 6, "crush_stone" => 10, "make_cheese" => 15,
            "mill_flour" => 4, "bake_bread" => 8, "make_sugar" => 6,
            "make_cream" or "make_curd" => 15,
            "smelt_steel" => 15, "smelt_copper" => 8, "make_aluminum" => 15,
            "roll_beams" or "roll_sheet" or "draw_wire" => 8,
            "make_coke" => 5, "make_lubricant" or "make_bitumen" or "make_plastic" => 12,
            "mix_concrete" => 21, "mix_asphalt" => 14, "make_glass" => 31,
            "assemble_furniture" => 41, "assemble_windows" => 38,
            "make_box" or "plastic_box" => 9, "glass_box" => 17,
            "assemble_motor" => 46, "assemble_conveyor" => 63, "make_spare" => 18,
            "make_board" => 62, "make_chip" => 27, "make_controller" => 33,
            "make_electronics" => 28, "assemble_drive" => 65, "make_prochip" => 100,
            "bake_milk" or "bake_curd" or "bake_cream" => 31,
            _ => 2*r.Ticks
        },
        _ => throw new ArgumentOutOfRangeException(nameof(pace))
    };

    public static EconomyProfile Create(EconomyProfile control, int pace = 4, bool lean = false)
    {
        var basis = LivingEconomy.Create(control);
        var w = basis.World;
        var rules = w.Rules;
        var industry = rules.Industry!;
        var supply = industry.Supply!;
        var shops = rules.Workshops!;
        var schedule = shops.Schedule.Select(s=>s with {Ticks=Cycle(s,pace)}).ToArray();
        var content = rules.ProductionContent!;
        var development = rules.Development!;
        // Пересчёт производной версии, штата, энергии и каталога продукции
        // выполняет общий ResolveCustom. Почасовые ставки и корзины не меняются.
        RecipeDefinition Prepare(RecipeDefinition r)
        {
            var timing = schedule.FirstOrDefault(x=>x.Id==r.Id);
            if (timing==null) return r;
            int staff = Math.Max(2, (int)((r.RequiredStaff*r.FullStaffTicks+timing.Ticks-1)/timing.Ticks));
            long output = r.Id switch
            {
                "bake_bread" or "make_spare" => 3,
                "bake_milk" or "bake_curd" or "bake_cream" or "make_board" => 4,
                "make_box" or "plastic_box" => 8, "glass_box" => 15,
                _ => r.OutputQuantity
            };
            return r with
            {
                RequiredStaff=staff, MinimumStaff=Math.Min(staff,Math.Max(1,(staff+4)/5)),
                OutputQuantity=output, Inputs=r.Id=="assemble_windows"
                    ? [..r.Ingredients.Select(x=>x.ItemId=="glass" ? x with { Quantity=1 } : x)] : r.Inputs
            };
        }
        // У одного товара одна шкала независимо от версии оснастки.
        long Credit(IndustryProduct p)
        {
            var r=w.Recipes.Single(x=>x.Id==content.Versions.Single(v=>v.RecipeId==p.RecipeId).BaseRecipe);
            long work=(r.RequiredStaff*r.FullStaffTicks+Prepare(r).OutputQuantity-1)/Prepare(r).OutputQuantity;
            long value=w.Items.Single(x=>x.Id==p.ItemId).BasePriceMinor;
            return Math.Clamp((work+value/100+1)/2,3,200);
        }
        BuildingLevelDefinition Level(BuildingLevelDefinition l)
        {
            if(l.Level==1) return l;
            return l with
            {
                PriceMinor=l.PriceMinor*(lean ? 50 : 75)/100,
                Materials=[..l.Materials.Select(m=>m with {Quantity=Math.Max(1,(m.Quantity+1)/2)})]
            };
        }
        var variant=VNextLabEconomyProfile.ResolveCustom(basis with
        {
            Id=ProfileId, VNext=null,
            World=w with
            {
                Recipes=[..w.Recipes.Select(Prepare)],
                BuildingTypes=[..w.BuildingTypes.Select(b=>b.Kind!=BuildingKind.Production ? b :
                    b with {Levels=[..b.Levels.Select(Level)]})],
                Rules=rules with
                {
                    Industry=industry with {Supply=supply with
                    {
                        Living=supply.Living! with {SharedMarket=true,Components=true,RegionalMinor=175}
                    }},
                    ProductionContent=content with {Modernizations=[..content.Modernizations.Select(m=>m with
                    {
                        PriceMinor=m.PriceMinor*(lean?45:70)/100
                    })]},
                    Workshops=shops with {IndustrialPace=pace, Schedule=[..schedule]},
                    Development=development with
                    {
                        PracticeLimit=600, PaidFactor=lean?3:2,
                        ExpansionXp=lean ? [600,3000,12000,40000] : [1000,4000,14000,40000],
                        Industries=[..development.Industries.Select(i=>i with
                        {
                            Products=[..i.Products.Select(p=>p with {XpPerUnit=Credit(p)})]
                        })]
                    }
                }
            }
        });
        return variant with {VNext=basis.VNext! with
        {
            ProjectionPayloadSha256=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(variant)),
            ActiveCapabilities=[..basis.VNext.ActiveCapabilities,ProfileId]
        }};
    }
}
