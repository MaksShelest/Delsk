using System.Text.Json;
using System.Text.Json.Nodes;
using Simulation.Core;

namespace Simulation.Hosting;

/// <summary>Сценарные цены 2024 года. Денежная единица каталога равна одному рублю.</summary>
public static class RealEconomyV1
{
    public const string ProfileId = "real-economy-v1";

    private static readonly ItemDefinition[] Items =
    [
        new("wood",3,60), new("grain",3,60), new("stone",5,12), new("iron_ore",3,50),
        new("copper_ore",3,740), new("sand",3,8), new("beet",3,18), new("milk",4,220),
        new("coke",2,95), new("soda",1,35), new("limestone",2,8), new("cement",3,65),
        new("bitumen",1,60), new("plank",3,170), new("steel",4,350), new("copper",1,865),
        new("gravel",5,40), new("flour",3,125), new("sugar",1,50), new("bread",1,45),
        new("cheese",2,700), new("curd",2,405), new("cream",1,350), new("wire",1,990),
        new("beam",5,470), new("steel_sheet",4,460), new("glass",4,185), new("concrete",6,105),
        new("asphalt",6,130), new("furniture",12,2300), new("window",9,1950), new("pastry",1,52),
        new("motor",9,5400), new("conveyor",24,14500)
    ];

    private static RecipeDefinition Batch(RecipeDefinition r)
    {
        RecipeDefinition Line(int units, int staff, int ticks, params int[] quantities)
        {
            if (quantities.Length != r.Inputs.Length) throw new ArgumentException(r.Id);
            return r with
            {
                OutputQuantity = units, RequiredStaff = staff, MinimumStaff = 1, FullStaffTicks = ticks,
                Inputs = [..r.Inputs.Select((i, n) => i with { Quantity = quantities[n] })]
            };
        }
        // Порядок входов фиксирован исходным каталогом I6-C8D.
        return r.Id switch
        {
            "saw_planks" => Line(12,3,12,16),
            "mill_flour" => Line(12,2,8,16),
            "bake_bread" => Line(50,3,24,4),
            "crush_stone" => Line(11,2,6,12),
            "make_cheese" => Line(3,2,12,6),
            "smelt_steel" => Line(8,4,14,6,14),
            "smelt_copper" => Line(10,4,14,10),
            "make_sugar" => Line(25,2,10,36),
            "make_curd" => Line(5,2,12,6),
            "make_cream" => Line(5,2,10,5),
            "draw_wire" => Line(8,3,13,8),
            "roll_beams" => Line(8,3,13,8),
            "roll_sheet" => Line(8,3,12,8),
            "make_glass" => Line(8,3,13,1,6,6),
            "mix_concrete" => Line(10,2,9,3,6,5),
            "mix_asphalt" => Line(10,2,11,5,7,5),
            "assemble_furniture" => Line(1,3,14,6,1),
            "assemble_windows" => Line(1,3,12,2,2,1),
            "bake_milk" => Line(50,3,23,3,1,6),
            "bake_curd" => Line(50,3,20,1,3,6),
            "bake_cream" => Line(50,3,21,1,3,6),
            "assemble_motor" => Line(1,4,24,4,2),
            "assemble_conveyor" => Line(1,5,38,1,8,12),
            _ => throw new ArgumentException(r.Id)
        };
    }

    private static BuildingLevelDefinition Level(BuildingTypeDefinition b, BuildingLevelDefinition l)
    {
        if (b.Kind == BuildingKind.Shop) return l with { InputCapacity = 400, PriceMinor = 8000 };
        if (b.Kind == BuildingKind.Warehouse) return l.Level switch
        {
            1 => l with { InputCapacity = 1000, PriceMinor = 15000, Materials = [new("plank",12),new("steel",4)] },
            2 => l with { InputCapacity = 3000, PriceMinor = 35000, Materials = [new("plank",30),new("steel",15)] },
            _ => l with { InputCapacity = 8000, PriceMinor = 80000, Materials = [new("plank",60),new("steel",40),new("concrete",25)] }
        };
        int start = b.Id switch
        {
            "woodworking" or "food" => 20000, "materials" or "dairy" => 25000,
            "metallurgy" => 35000, "machinery" => 45000, _ => throw new ArgumentException(b.Id)
        };
        var (price, capacity) = l.Level switch
        {
            1 => (start,240), 2 => (40000,600), 3 => (80000,1200),
            4 => (160000,2400), _ => (300000,4000)
        };
        return l with
        {
            PriceMinor = price, InputCapacity = capacity, OutputCapacity = capacity,
            Materials = l.Level switch
            {
                1 => [new("steel",start/5000),new("wood",20)],
                2 => [new("plank",30),new("steel",28)],
                3 => [new("plank",60),new("steel",56)],
                4 => [new("concrete",100),new("motor",2),new("plank",60),new("steel",80)],
                _ => [new("concrete",200),new("conveyor",2),new("motor",3),new("plank",80),new("steel",144)]
            }
        };
    }

    private static EquipmentTypeDefinition Equipment(EquipmentTypeDefinition t)
    {
        int price = t.Id switch
        {
            "extract_field" => 70000, "extract_forest" => 20000, "extract_dairy" => 25000,
            "extract_mine" => 30000, _ => throw new ArgumentException(t.Id)
        };
        int crew = t.Id == "extract_mine" ? 1 : 2;
        return t with { Levels = [new(1,price,2,2,180,1,1,15),new(2,price,6,2,500,crew,crew,15)] };
    }

    private static ResourceTypeBalance Deposit(ResourceTypeBalance d)
    {
        var (capacity, recovery, cost) = d.ItemId switch
        {
            "wood" => (160,240,10000), "grain" or "beet" => (160,16,6000),
            "milk" => (80,24,18000), "copper_ore" => (50,3600,45000),
            "iron_ore" => (200,3600,9000), _ => (300,3600,3000)
        };
        ResourceSiteRules Site(bool shared) => new(shared, shared ? capacity : 2*capacity, 1,
            shared ? recovery : recovery/2, cost, cost/10, 1200);
        return new(d.ItemId, Site(false), Site(true));
    }

    private static FleetRules Transport(FleetRules fleet) => fleet with
    {
        BaseHandling = 25,
        Models = [..fleet.Models.Select(m => m.Id switch
        {
            "sputnik20" => new VehicleModel(m.Id,"Спутник",60,60,60000,25),
            "muravey70" => new VehicleModel(m.Id,"Муравей",45,180,110000,50),
            "eger70" => new VehicleModel(m.Id,"Егерь",55,240,180000,50),
            "vector200" => new VehicleModel(m.Id,"Вектор",50,500,300000,100),
            "trakt_d1" => m with { PriceMinor = 150000, CapacityVolume = 180, HandlingMax = 50 },
            _ => m
        })],
        Kits = [..fleet.Kits.Select(k => k.Level == 1 ? k with { Throughput = 50, PriceMinor = 12000 }
            : k with { PriceMinor = 30000 })],
        Platforms = [..fleet.Platforms.Select(p => p.Level switch
        {
            1 => p with { Throughput = 25 }, 2 => p with { Throughput = 50, PriceMinor = 15000 },
            _ => p with { PriceMinor = 35000 }
        })]
    };

    public static EconomyProfile Create(EconomyProfile control)
    {
        if (control.Id != VNextI6C8DBalanceProfile.ProfileId || control.VNext is not { } provenance)
            throw new ArgumentException("Expected I6-C8D control");
        var w = control.World;
        var r = w.Rules;
        var production = r.ProductionContent!;
        var versions = production.Versions.ToDictionary(v => v.RecipeId);
        var recipes = w.Recipes.Select(x => versions[x.Id].Version == 1 ? Batch(x) : x).ToArray();
        long Xp(string id)
        {
            long quantity = recipes.Single(b => b.Id == versions[id].BaseRecipe).OutputQuantity;
            return (100 + quantity/2) / quantity;
        }
        var development = r.Development!;
        var city = r.City!;
        var npc = JsonNode.Parse(control.Npc.GetRawText())!.AsObject();
        npc["cashReserveMinor"] = 6000;
        npc["batchQuantity"] = 16;
        var world = w with
        {
            StartingCashMinor = 30000, PlotPriceMinor = 6000, ShopSitePriceMinor = 6000,
            Items = [..Items], Recipes = recipes, EquipmentTypes = w.EquipmentTypes.Select(Equipment).ToArray(),
            Resources = w.Resources!.Select(Deposit).ToArray(),
            BuildingTypes = [..w.BuildingTypes.Select(b => b with
            {
                Levels = [..b.Levels.Select(l => Level(b,l))],
                WorkshopOutfit = b.WorkshopOutfit is null ? null : new(15000,[new("plank",10),new("steel",8)])
            })],
            Labor = w.Labor with { MobilityNumerator = 2, GrowthPeriodTicks = 180, SalaryChangeDelayTicks = 10 },
            Support = w.Support with { SectionCapacity = 400 },
            CapitalDemand = w.CapitalDemand with
            {
                BootstrapBaseBudgetMinor = 14000, DemandNumerator = 10, OrderTtlTicks = 300,
                Allocation = new(4,60,2)
            },
            Rules = r with
            {
                PlayerWageStepMinor = 1, Movement = MovementRules.Real, Handling = new(10,10),
                Workshops = new(2,true) { RecipeStaffing = true },
                Storage = r.Storage! with { GroundCapacity = 100 },
                Fleet = Transport(r.Fleet!),
                Roads = r.Roads! with { Stages = [
                    new(1,30,100,8,[new("gravel",3)]),
                    new(2,45,250,12,[new("gravel",6)]),
                    new(3,60,500,16,[new("asphalt",4),new("concrete",2)]) ] },
                Services = new(MinimumFeeMinor:150, FixedFeeMinor:80, BlockFeeMinor:5, VolumeBlock:25,
                    DriverWageMinor:15, MinimumBufferTicks:180),
                City = city with
                {
                    Settlement = new(300000,25,1), SmallTown = new(650000,40,3), DevelopedTown = new(1500000,70,6)
                },
                Development = development with
                {
                    ExpansionXp = [4000,10000,22000,40000],
                    Industries = [..development.Industries.Select(i => i with
                    {
                        Products = [..i.Products.Select(p => p with { XpPerUnit = Xp(p.RecipeId) })]
                    })]
                },
                ProductionContent = production with
                {
                    Imports = [..production.Imports.Select(i => i with
                    {
                        UnitPriceMinor = (Items.Single(x => x.Id == i.ItemId).BasePriceMinor*5+3)/4,
                        Package = i.ItemId switch { "steel" => 48, "glass" => 12, "asphalt" => 32, _ => 40 },
                        RefreshTicks = 600
                    })],
                    Modernizations = [..production.Modernizations.Select(m => m with { PriceMinor = m.Version == 2 ? 20000 : 45000 })]
                }
            }
        };
        var profile = VNextLabEconomyProfile.ResolveCustom(control with
        {
            Id = ProfileId, World = world, Npc = JsonSerializer.SerializeToElement(npc), VNext = null
        });
        return profile with { VNext = provenance with
        {
            ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities = [..provenance.ActiveCapabilities,ProfileId],
            Limitations = ["Experimental 2024 price scale. Physical units and capital costs are approximate."]
        } };
    }
}
