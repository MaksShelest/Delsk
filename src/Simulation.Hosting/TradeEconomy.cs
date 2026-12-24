using Simulation.Core;

namespace Simulation.Hosting;

public static class TradeEconomy
{
    public const string ProfileId = "real-economy-v1-15-trade";

    // Средние открытые заявки за тысячу тиков с глубиной 80% и предельные объёмы E6.7.10.
    private static ExchangeRules Exchange() => new([
        new("aluminum",5,80,150,0),
        new("asphalt",16,80,150,0),
        new("bauxite",67,60,150,0),
        new("beam",10,80,150,0),
        new("beet",207,60,150,0),
        new("bitumen",40,75,145,95),
        new("board",0,85,155,0),
        new("box",53,75,145,0),
        new("bread",10,75,145,0),
        new("cement",55,75,145,0),
        new("cheese",15,75,145,95),
        new("chip",0,85,155,0),
        new("coal",97,60,150,0),
        new("coke",71,75,145,0),
        new("concrete",12,80,150,95),
        new("controller",1,85,155,105),
        new("conveyor",2,85,155,105),
        new("copper",17,75,145,0),
        new("copper_ore",83,60,150,0),
        new("cream",9,75,145,0),
        new("curd",6,75,145,0),
        new("drive",0,85,155,0),
        new("electronics",3,85,155,105),
        new("flour",10,75,145,0),
        new("furniture",3,80,150,0),
        new("glass",15,80,150,95),
        new("grain",71,60,150,0),
        new("gravel",299,75,145,0),
        new("iron_ore",83,60,150,0),
        new("limestone",449,60,150,0),
        new("lubricant",16,75,145,0),
        new("milk",35,60,150,0),
        new("motor",7,85,155,105),
        new("oil",57,60,150,0),
        new("pastry",10,80,150,0),
        new("plank",247,75,145,0),
        new("plastic",36,75,145,95),
        new("prochip",0,85,155,0),
        new("quartz",60,60,150,0),
        new("sand",448,60,150,0),
        new("soda",99,60,150,0),
        new("spare",9,80,150,0),
        new("steel",6,80,150,0),
        new("steel_sheet",11,80,150,0),
        new("stone",302,60,150,0),
        new("sugar",10,75,145,0),
        new("window",4,80,150,0),
        new("wire",9,80,150,0),
        new("wood",71,60,150,0),
    ], [new("prochip",2,88000), new("drive",2,62000)]);

    public static IEnumerable<KitPart> ReferenceParts() => Exchange().Parts;

    public static ProcurementRules Institutions() => new([
        new(Institution.School,"furniture",1,SupplyUse.Replacement,false),
        new(Institution.School,"glass",2,SupplyUse.Maintenance,true),
        new(Institution.Hospital,"glass",2,SupplyUse.Maintenance,true),
        new(Institution.Hospital,"plastic",4,SupplyUse.Consumable,true),
        new(Institution.TownHall,"plastic",2,SupplyUse.Consumable,false),
        new(Institution.TownHall,"electronics",1,SupplyUse.Replacement,false,2),
        new(Institution.Hospital,"window",1,SupplyUse.Replacement,true,2,1),
        new(Institution.Utilities,"spare",3,SupplyUse.Maintenance,true),
        new(Institution.Utilities,"lubricant",6,SupplyUse.Consumable,true),
        new(Institution.Utilities,"steel",3,SupplyUse.Maintenance,true),
        new(Institution.Utilities,"plank",6,SupplyUse.Maintenance,true),
        new(Institution.Utilities,"concrete",6,SupplyUse.Maintenance,true),
        new(Institution.Utilities,"wire",3,SupplyUse.Maintenance,true)
    ]);

    public static EconomyProfile Create(EconomyProfile control)
    {
        var original=RealEconomyV115.Create(control);
        var world=original.World;
        var rules=world.Rules;
        var content=rules.ProductionContent!;
        var development=rules.Development!;
        var buildings=world.BuildingTypes.ToArray();
        var industries=development.Industries.ToArray();
        var recipes=world.Recipes.ToList();
        var items=world.Items.ToList();
        var schedule=rules.Workshops!.Schedule;
        void Add(string id,string industry,string template,string product,int ticks,long price, MaterialCost[] inputs)
        {
            var basis=recipes.Single(r=>r.Id==template);
            items.Add(world.Items.Single(x=>x.Id==basis.OutputItem) with { Id=product, BasePriceMinor=price });
            recipes.Add(basis with {Id=id,OutputItem=product,OutputQuantity=1,Inputs=[..inputs],
                FullStaffTicks=ticks,BaseFullStaffTicks=ticks,EnergyPerBatchMinor=ticks*2});
            schedule=schedule.Add(new(id,ticks,100));
            content=content with {Versions=content.Versions.Add(new(id,id,1,3)),
                Imports=content.Imports.Add(new(product,2,1000,price))};
            int i=Array.FindIndex(industries,x=>x.Id==industry);
            var prior=industries[i].Products.Single(x=>x.RecipeId==template);
            industries[i]=industries[i] with {Products=industries[i].Products.Add(prior with
                { RecipeId=id,ItemId=product,Quantity=1,TechnologyLevel=3 })};
            int b=Array.FindIndex(buildings,x=>x.Id==industry);
            buildings[b]=buildings[b] with {Levels=[..buildings[b].Levels.Select(l=>l.Level<3 ? l :
                l with {AdditionalRecipeIds=[..l.AdditionalRecipeIds,id]})]};
        }
        Add("make_prochip","electronics","make_chip","prochip",75,88000,
            [new("copper",2),new("quartz",4),new("plastic",5),new("glass",5)]);
        Add("assemble_drive","machinery","assemble_motor","drive",30,62000,
            [new("steel",3),new("wire",2),new("spare",1),new("lubricant",4)]);
        var industry=rules.Industry!;
        var city=industry.City!;
        var policy=city.Policy! with { Institutions=Institutions(), Exchange=Exchange(), DurableWait=200 };
        var profile=VNextLabEconomyProfile.ResolveCustom(original with
        {
            Id=ProfileId,VNext=null,World=world with
            {
                CapitalDemand=world.CapitalDemand with { PeriodTicks=200,OrderTtlTicks=200 },
                Items=[..items],BuildingTypes=buildings,Recipes=[..recipes],
                // Худшая волна электроники с доставкой даёт 155% × 1,06 × 1,04.
                // Старый предел 150% исключал даже самую дешёвую поставку.
                Rules=rules with {CityDemand=rules.CityDemand! with {PricePercent=175},ProductionContent=content,Development=development with {Industries=[..industries]},
                    Workshops=rules.Workshops with {Schedule=schedule},
                    Industry=industry with {City=city with {Policy=policy}}}
            }
        });
        return profile with {VNext=original.VNext! with
        {
            ProjectionPayloadSha256=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities=[..original.VNext.ActiveCapabilities,ProfileId]
        }};
    }
}
