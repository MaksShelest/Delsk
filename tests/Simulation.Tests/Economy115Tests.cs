using System.Text;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class Economy115Tests
{
    private static EconomyProfile Profile() =>
        RealEconomyV115.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));

    private static ScenarioDefinition City115(ContractAccess access = ContractAccess.Disabled,
        bool dynamicJobs = false, bool migration = false, int participants = 10)
    {
        var profile = Profile();
        var scenario = OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3),profile,
            new(participants-1,Seed:42,StartingIndustry:"food"),vnextBalance:MapDesignTests.Balance()).Scenario;
        var industry = scenario.Economy!.Industry!;
        var city = industry.City!;
        var policy = city.Policy! with { Contracts = access, DynamicEmployment = dynamicJobs, Migration = migration };
        return scenario with
        {
            Elections = scenario.Elections! with { PauseForBallots = false },
            Economy = scenario.Economy with { Industry = industry with { City = city with { Policy = policy } } }
        };
    }

    private static GameSession Start(ScenarioDefinition scenario) => new(new(scenario), researchMode:ResearchMode.Fast);

    [Fact]
    public void IsolatedProfileKeepsOldCatalogAndFinalPrices()
    {
        var mobile = MobileEquipmentI4Tests.Profile();
        var control = RealEconomyV114.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(mobile));
        var profile = EconomyProfile.Read(Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(Profile())));
        Assert.Equal(RealEconomyV115.ProfileId,profile.Id);
        Assert.Equal(RealEconomyV18.ProfileId,EconomyCatalog.ForNewGame(mobile).Id);
        Assert.Equal(102,control.World.Recipes.Length);
        Assert.Null(control.World.Rules.Industry!.City!.Policy);
        Assert.NotEqual(control.VNext!.ProjectionPayloadSha256,profile.VNext!.ProjectionPayloadSha256);
        Assert.False(profile.World.Rules.Industry!.Packaging);
        Assert.True(profile.World.Rules.StartingSpecializations!.BasicSupport);
        Assert.Equal(30000,profile.World.StartingCashMinor);
        Assert.Equal(47,profile.World.Items.Length);
        Assert.Equal(
            "aluminum=1289 asphalt=1448 bauxite=268 beam=2206 beet=76 bitumen=1298 board=2947 box=166 " +
            "bread=432 cement=170 cheese=1554 chip=1582 coal=110 coke=528 concrete=1293 controller=9600 " +
            "conveyor=27764 copper=1184 copper_ore=128 cream=725 curd=802 electronics=9894 flour=440 " +
            "furniture=7911 glass=1202 grain=106 gravel=515 iron_ore=142 limestone=75 lubricant=638 milk=132 " +
            "motor=11376 oil=282 pastry=1187 plank=618 plastic=695 quartz=235 sand=114 soda=95 spare=1020 " +
            "steel=1234 steel_sheet=2128 stone=69 sugar=384 window=7228 wire=1006 wood=114",string.Join(" ",profile.World.Items.OrderBy(x => x.Id,StringComparer.Ordinal)
            .Select(x => x.Id+"="+x.BasePriceMinor)));
        foreach (var import in profile.World.Rules.ProductionContent!.Imports)
        {
            long basis = profile.World.Items.Single(x => x.Id == import.ItemId).BasePriceMinor;
            Assert.Equal((basis*profile.World.Rules.Industry.Terms(import.ItemId).Ask+99)/100,import.UnitPriceMinor);
        }
    }

    [Fact]
    public void FullCrewExecutesAll108BatchesWithExactInputsEnergyAndWages()
    {
        var world = Profile().World;
        var products = world.Rules.Development!.Industries
            .SelectMany(i => i.Products.Select(p => (i.Id,Product:p))).ToDictionary(x => x.Product.RecipeId);
        var prices = world.Items.ToDictionary(x => x.Id);
        Assert.Equal(108,world.Recipes.Length);
        Assert.Equal(
            "assemble_conveyor=24 assemble_conveyor_v2=108 assemble_conveyor_v3=60 assemble_furniture=9 " +
            "assemble_furniture_v2=40 assemble_furniture_v3=23 assemble_motor=15 assemble_motor_v2=68 " +
            "assemble_motor_v3=38 assemble_windows=8 assemble_windows_v2=35 assemble_windows_v3=20 " +
            "bake_bread=5 bake_bread_v2=21 bake_bread_v3=12 bake_cream=11 bake_cream_v2=48 bake_cream_v3=27 " +
            "bake_curd=11 bake_curd_v2=48 bake_curd_v3=27 bake_milk=11 bake_milk_v2=48 bake_milk_v3=27 " +
            "crush_stone=4 crush_stone_v2=16 crush_stone_v3=9 draw_wire=4 draw_wire_v2=18 draw_wire_v3=10 " +
            "glass_box=4 glass_box_v2=16 glass_box_v3=9 make_aluminum=5 make_aluminum_v2=23 " +
            "make_aluminum_v3=13 make_bitumen=3 make_bitumen_v2=14 make_bitumen_v3=8 make_board=11 " +
            "make_board_v2=48 make_board_v3=27 make_box=2 make_box_v2=9 make_box_v3=5 make_cheese=4 " +
            "make_cheese_v2=18 make_cheese_v3=10 make_chip=9 make_chip_v2=41 make_chip_v3=23 make_coke=2 " +
            "make_coke_v2=9 make_coke_v3=5 make_controller=12 make_controller_v2=54 make_controller_v3=30 " +
            "make_cream=3 make_cream_v2=14 make_cream_v3=8 make_curd=4 make_curd_v2=18 make_curd_v3=10 " +
            "make_electronics=14 make_electronics_v2=62 make_electronics_v3=35 make_glass=6 make_glass_v2=26 " +
            "make_glass_v3=15 make_lubricant=3 make_lubricant_v2=14 make_lubricant_v3=8 make_plastic=3 " +
            "make_plastic_v2=14 make_plastic_v3=8 make_spare=6 make_spare_v2=27 make_spare_v3=15 " +
            "make_sugar=5 make_sugar_v2=21 make_sugar_v3=12 mill_flour=3 mill_flour_v2=14 mill_flour_v3=8 " +
            "mix_asphalt=6 mix_asphalt_v2=26 mix_asphalt_v3=15 mix_concrete=6 mix_concrete_v2=26 " +
            "mix_concrete_v3=15 plastic_box=2 plastic_box_v2=9 plastic_box_v3=5 roll_beams=4 " +
            "roll_beams_v2=18 roll_beams_v3=10 roll_sheet=3 roll_sheet_v2=14 roll_sheet_v3=8 saw_planks=2 " +
            "saw_planks_v2=9 saw_planks_v3=5 smelt_copper=4 smelt_copper_v2=18 smelt_copper_v3=10 " +
            "smelt_steel=5 smelt_steel_v2=23 smelt_steel_v3=13",string.Join(" ",world.Recipes.OrderBy(r => r.Id,StringComparer.Ordinal)
            .Select(r => r.Id+"="+r.FullStaffTicks)));
        foreach (var r in world.Recipes)
        {
            var (id,product) = products[r.Id];
            var level = world.BuildingTypes.Single(t => t.Id == id).Levels[product.TechnologyLevel-1];
            Assert.Contains(r.Id,level.UnlockedRecipes);
            Assert.Equal(r.OutputQuantity,product.Quantity);
            Assert.True(r.Ingredients.Sum(x => x.Quantity*prices[x.ItemId].UnitVolume) <= level.InputCapacity);
            Assert.True(r.OutputQuantity*prices[r.OutputItem].UnitVolume <= level.OutputCapacity);
            Assert.Equal(2*r.BaseFullStaffTicks,r.EnergyPerBatchMinor);
            // Изолированный цех. Компоненты добываются на подготовленных узлах.
            var d = Fixtures.Cycle() with
            {
                Items = world.Items, Recipes = [r], CapitalOffers = [], Population = 20,
                Participants = [new(1,100000,new(0,0),4000),new(2,0,new(0,0),4000)],
                ResourceNodes = [..r.Ingredients.Select(x => new ResourceNodeDefinition(x.ItemId,new(0,0)))],
                Enterprises = [new(1,1,new(0,0),r.Id,level.InputCapacity,level.OutputCapacity,r.RequiredStaff,20,5)],
                Economy = new(Workshops:world.Rules.Workshops)
            };
            var s = Start(d);
            var line = s.Engine.Observe(new(1)).OwnEnterprises.Single();
            foreach (var x in r.Ingredients)
            {
                Step(s,new(ActionKind.Harvest,ItemId:x.ItemId,Quantity:x.Quantity));
                Idle(s);
                Step(s,new(ActionKind.Transfer,Source:Carrier(s),Destination:line.InputId,ItemId:x.ItemId,Quantity:x.Quantity));
                Idle(s);
            }
            long start = s.Engine.Tick;
            Step(s,new(ActionKind.SetProductionEnabled,Enterprise:line.Id,Enabled:true));
            s.AdvanceTo(start+r.FullStaffTicks-1);
            Assert.Equal(0,WorkshopD1Tests.Enterprise(s).CompletedBatches);
            s.Step();
            Assert.Equal(1,WorkshopD1Tests.Enterprise(s).CompletedBatches);
            Assert.Equal(r.OutputQuantity,Inventory(s,line.OutputId).Stock.Single().Quantity);
            Assert.Equal(r.EnergyPerBatchMinor,WorkshopD1Tests.Enterprise(s).EnergyPaidMinor);
            foreach (var x in r.Ingredients)
                Assert.Equal(x.Quantity,s.Engine.Inspect().Flows.Single(f => f.ItemId == x.ItemId).RecipeInput);
            s.Step();
            Assert.Equal(333L*105*r.RequiredStaff*r.FullStaffTicks/10000,
                s.Engine.Ledger().Where(l => l.Reason == "Wages").Sum(l => l.AmountMinor));
            s.Engine.ValidateInvariants();
        }
    }

    [Theory]
    [InlineData(4,80)]
    [InlineData(10,200)]
    public void EmploymentAndPaidTimeScaleWithoutDoublePay(int count,int residents)
    {
        var s = Start(City115(participants:count));
        s.AdvanceTo(100);
        var city = s.Engine.Community()!;
        Assert.Equal(residents,city.Residents);
        Assert.Equal(residents,city.PrivateJobs+city.Data.Jobs.Sum()+city.Unemployed);
        Assert.Equal(0,city.Error);
        if (count != 10) return;
        Assert.Equal(new long[]{70,4,4,4},city.Data.Jobs);
        Assert.Equal(118,city.Unemployed);
        Assert.Equal(new long[]{25725,1470,1260,1470},city.Data.Salary);
        Assert.Equal(8200,city.Data.Facts!.CivicTicks.Sum());
        Assert.Equal(city.Data.Salary.Sum()*5/100,s.Engine.Ledger().Where(l=>l.Reason.StartsWith("ResidentIncomeTax:",StringComparison.Ordinal)).Sum(l=>l.AmountMinor));
        Assert.Equal(city.Data.Living!.Allocated.Sum(),city.Funded);
        Assert.Equal(28,city.Data.Consumers!.Totals.Single(x=>x.Item=="bread").Demand);
    }

    [Fact]
    public void LoadingOpenOrdersDoesNotReallocateBudgetBetweenDeadlines()
    {
        var original=Start(City115());
        foreach (long at in new long[]{100,120,200,300,600,900,1000,1100})
        {
            original.AdvanceTo(at);
            var copy=Resume(original);
            foreach (var run in new[]{original,copy}) run.AdvanceTo(at+1);
            Assert.Equal(original.Engine.Community()!.Data.Wallet,copy.Engine.Community()!.Data.Wallet);
            Assert.Equal(original.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        }
    }

    [Fact]
    public void WaitingBudgetAndPreviousSavingsSurviveLoad()
    {
        var s=Start(City115());
        s.AdvanceTo(905);
        var before=s.Engine.Community()!;
        Assert.NotEmpty(before.Data.Consumers!.Active);
        var copy=Resume(s);
        foreach (var run in new[]{s,copy}) run.AdvanceTo(1100);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        var city=Resume(s).Engine.Community()!;
        var data=city.Data;
        var facts=data.Facts!;
        Assert.InRange(facts.DurablePaid,1,Math.Min(85000,before.Data.Living!.Savings));
        Assert.Equal(new long[]{4,3,4},facts.Purchases.Select(r=>r.Demand));
        Assert.Equal(city.Paid,data.Consumers!.Totals.Sum(x=>x.LocalMinor+x.ImportMinor));
        Assert.Equal(facts.DurablePaid,facts.Purchases.Sum(x=>x.LocalMinor+x.ImportMinor));
        Assert.Equal(0,city.Error);
        Assert.Equal(city.Funded*100+((city.Funded+data.Living!.Savings+facts.DurablePaid-data.Expired)*65)%100,
            (city.Funded+data.Living.Savings+facts.DurablePaid-data.Expired)*65);
        Assert.Equal(data.Living.Savings+data.Wallet.Sum(),s.Engine.Inspect().Accounts.Single(a=>a.Kind=="WagesSink").BalanceMinor);
        Assert.All(data.Consumers.Totals,x=>Assert.True(x.Balanced()));
    }

    [Fact]
    public void PartialOrderCanUseOtherFreeGroupsButNeverTheirReservedMoney()
    {
        var town=new CommunityData { Wallet = [1,8,7,0,0,0,0] };
        long[] free = [0,2,7,0,0,0,0];
        Assert.Equal(9,SimulationEngine.Reassign(town,free,0,15));
        Assert.Equal(10,town.Wallet[0]);
        Assert.Equal(6,town.Wallet[1]);
        Assert.Equal(0,SimulationEngine.Reassign(town,free,2,6));
        var s=Start(City115());
        s.AdvanceTo(225);
        Assert.Contains(s.Engine.Community()!.Data.Consumers!.Recent.SelectMany(x=>x.Items),
            r=>r.ImportUnits>0 && r.ImportUnits<r.Demand);
    }

    [Fact]
    public void MunicipalShiftIsPhysicalExclusiveTaxedAndReplayable()
    {
        var d=City115(ContractAccess.Always);
        var hall=d.Layout!.CivicObjects.Single(x=>x.Kind=="town_hall").Entry;
        var s=Start(d);
        var start=PlayerDesk.MunicipalShift();
        Step(s,start,accepted:false);
        Move(s,hall);
        Assert.Contains(ContextActions.Read(s.Engine,new(1),d,"ru"),x=>x.Command?.Kind==start.Kind);
        Step(s,start);
        var command=s.CommandTape[^1].Command;
        Assert.Equal(ResultStatus.Accepted,s.Engine.Enqueue(new(1),command)!.Status);
        Step(s,start,accepted:false);
        Step(s,PlayerDesk.Move(hall.X+1,hall.Z),accepted:false);
        Assert.Contains(ContextActions.Read(s.Engine,new(1),d,"en"),x=>x.Command?.Kind==ActionKind.CancelMunicipalShift);
        Step(s,PlayerDesk.MunicipalShift(true));
        Assert.DoesNotContain(s.Engine.Ledger(),l=>l.Reason=="MunicipalShiftPay");
        Step(s,start);
        long end=s.Engine.Tick+180;
        s.AdvanceTo(end-1);
        var copy=Resume(s);
        long cash=s.Engine.Observe(new(1)).Account.BalanceMinor;
        foreach(var run in new[]{s,copy}) run.Step();
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(cash+3000,s.Engine.Observe(new(1)).Account.BalanceMinor);
        Assert.False(s.Engine.Observe(new(1)).Participant.Busy);
        Step(s,start);
        s.AdvanceTo(s.Engine.Tick+180);
        var ledger=Resume(s).Engine.Ledger();
        long gross=ledger.Where(x=>x.Reason=="MunicipalShiftPay").Sum(x=>x.AmountMinor);
        Assert.Equal(gross,ledger.Where(x=>x.Reason=="MunicipalShiftGrant").Sum(x=>x.AmountMinor));
        Assert.Equal(6000,gross-ledger.Where(x=>x.Reason=="EnterpriseIncomeTax").Sum(x=>x.AmountMinor));
        Assert.Equal(gross*5/100, gross-6000);
        Assert.Equal(0,s.Engine.Community()!.Error);
        Assert.Equal(s.Engine.ComputeStateHash(),GameSession.Replay(d,s.CommandTape,s.Engine.Tick).Engine.ComputeStateHash());
    }

    [Fact]
    public void RecoveryEndsOnceOwnerHasOneShiftOfCash()
    {
        var d=City115(ContractAccess.Recovery);
        var hall=d.Layout!.CivicObjects.Single(x=>x.Kind=="town_hall").Entry;
        var s=Start(d with {Participants=[..d.Participants.Select(p=>p.Id==1?p with{CashMinor=0}:p)]});
        Move(s,hall);
        Step(s,PlayerDesk.MunicipalShift());
        s.AdvanceTo(s.Engine.Tick+180);
        Assert.Equal(3000,s.Engine.Observe(new(1)).Account.BalanceMinor);
        Step(s,PlayerDesk.MunicipalShift(),accepted:false);
        var off=Start(City115());
        Move(off,hall);
        Step(off,PlayerDesk.MunicipalShift(),accepted:false);
    }

    [Fact]
    public void FastAndScientificAgreeOnOrdersAndPayroll()
    {
        var scenario=City115(dynamicJobs:true,migration:true);
        var fast=Start(scenario);
        var scientific=new GameSession(new(scenario));
        fast.AdvanceTo(221);
        scientific.AdvanceTo(221);
        Assert.Equal(scientific.Engine.ComputeStateHash(),Resume(fast).Engine.ComputeStateHash());
        Assert.Equal(scientific.Engine.Ledger(),fast.Engine.Ledger());
    }

    [Fact]
    public void MigrationRequiresSustainedDistressAndOnlyRemovesAvailableWorkers()
    {
        var d=City115(migration:true);
        var rules=d.Economy!;
        var industry=rules.Industry! with { RemotePercent=0, OfficePercent=0, UtilityPercent=0, SocialPercent=0 };
        var s=Start(d with { Economy=rules with { Industry=industry } });
        s.AdvanceTo(1500);
        Assert.Equal(200,s.Engine.Community()!.Residents);
        s.AdvanceTo(1900);
        var copy=Resume(s);
        foreach (var run in new[]{s,copy}) run.AdvanceTo(2300);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        var city=Resume(s).Engine.Community()!;
        Assert.Equal(199,city.Residents);
        Assert.Equal(city.Residents,city.Unemployed);
        Assert.Equal(0,city.Income);
        Assert.Equal(0,city.Data.Facts!.DurablePaid);
        Assert.Equal(15,city.Data.Facts.Scores.Length);
        Assert.Equal(0,city.Error);
    }

    [Fact]
    public void GrowthStopsAtHousingLimitAndDoesNotCreateAdditionalJobs()
    {
        var d=City115(migration:true,dynamicJobs:true);
        var rules=d.Economy!;
        var industry=rules.Industry! with { RemotePercent=90, RemoteRate=2000 };
        var s=Start(d with { Economy=rules with { Industry=industry }, Labor=d.Labor! with { MaximumPopulation=202 } });
        s.AdvanceTo(1100);
        var city=Resume(s).Engine.Community()!;
        Assert.Equal(202,city.Residents);
        Assert.Equal(180,city.Data.Jobs[0]);
        Assert.Equal(180*1100,city.Data.Facts!.CivicTicks[0]);
        Assert.Equal(10,city.Unemployed);
        Assert.Equal(0,city.Error);
    }

    [Fact]
    public void FractionalNeedsAccumulateAtEightyResidents()
    {
        var s=Start(City115(participants:4));
        s.AdvanceTo(1000);
        var data=Resume(s).Engine.Community()!.Data;
        Assert.Equal(112,data.Consumers!.Totals.Single(r=>r.Item=="bread").Demand);
        Assert.Equal(8,data.Consumers.Totals.Single(r=>r.Item=="cheese").Demand);
        Assert.Equal(new long[]{1,1,1},data.Facts!.Purchases.Select(r=>r.Demand));
        Assert.Equal(new long[]{120,40,120},data.Facts.DurableCarry);
        Assert.InRange(data.Facts.DurablePaid,0,34000);
    }

    [Fact]
    public void MunicipalAidCannotSellFurnitureAgainstPendingBoxesAndSpendSavingsTwice()
    {
        // Магазин подготовлен для изоляции местного расчёта. На 600-м тике
        // нужны коробки, первая регулярная потребность в мебели возникает на 1100-м.
        var d=Industry17Tests.Setup(share:65,settings:Profile().World.Rules.Industry);
        var r=d.Economy!;
        var s=Start(d with
        {
            Population=200,Labor=d.Labor! with { MaximumPopulation=200 },
            Economy=r with
            {
                Workshops=r.Workshops! with { WagePercent=105 },
                CityDemand=r.CityDemand! with { PricePercent=150 },
                ProductionContent=r.ProductionContent! with { Trade=null }
            }
        });
        var shop=Stock(s,1,"furniture",4);
        Step(s,Sale(shop,"furniture",20));
        s.AdvanceTo(999);
        Assert.Equal(4,FleetE1Tests.Stock(s,shop.InputId,"furniture"));
        Assert.DoesNotContain(s.Engine.Ledger(),l=>l.Reason=="MunicipalFood");
        var copy=Resume(s);
        foreach (var run in new[]{s,copy}) run.AdvanceTo(1001);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        var restored=Resume(s).Engine;
        var city=restored.Community()!;
        var furniture=city.Data.Facts!.Purchases.Single(x=>x.Item=="furniture");
        Assert.Equal(4,furniture.LocalUnits);
        Assert.Equal(80,furniture.LocalMinor);
        Assert.Equal(80,restored.Ledger().Single(x=>x.Reason=="DurablePurchase").AmountMinor);
        Assert.Equal(0,city.Data.Consumers!.Totals.Single(x=>x.Item=="furniture").Demand);
        Assert.Equal(4,restored.Inspect().Flows.Single(x=>x.ItemId=="furniture").FinalUse);
        Assert.Equal(0,FleetE1Tests.Stock(s,shop.InputId,"furniture"));
        Assert.Equal(0,city.Error);
    }
}
