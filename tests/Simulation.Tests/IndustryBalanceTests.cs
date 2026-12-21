using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class IndustryBalanceTests
{
    private static EconomyProfile Control() =>
        VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());

    private static ScenarioDefinition City(bool full = false)
    {
        var profile = RealEconomyV111.Create(Control());
        return OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3), profile,
            new(9, Seed:42, SpecializationMode:"balanced", ExperimentalFullStart:full),
            vnextBalance:MapDesignTests.Balance()).Scenario;
    }

    [Fact]
    public void RebuildDoesNotMutateEarlierEconomiesOrDefaultClient()
    {
        var control = Control();
        var original = RealEconomyV110.Create(control);
        var before = VNextSupportedProfile.Serialize(original);
        var profile = RealEconomyV111.Create(control);
        Assert.Equal(before, VNextSupportedProfile.Serialize(original));
        Assert.Equal(before, VNextSupportedProfile.Serialize(RealEconomyV110.Create(control)));
        Assert.Equal(0, original.World.CapitalDemand.Allocation!.LotPercent);
        Assert.Equal(32, Assert.Single(original.World.Recipes.Single(r=>r.Id=="smelt_copper").Ingredients).Quantity);
        Assert.Equal(RealEconomyV18.ProfileId, EconomyCatalog.ForNewGame(MobileEquipmentI4Tests.Profile()).Id);
        Assert.DoesNotContain(EconomyCatalog.Choices, c=>c.Id==profile.Id);
        Assert.Equal(RealEconomyV111.ProfileId, EconomyProfile.Read(
            System.Text.Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(profile))).Id);
    }

    [Fact]
    public void FiniteLotsLeaveNoImportExportLoopAndRestoreTheSamePrices()
    {
        var s = City();
        var d = s.CapitalDemand!;
        var off = s with { CapitalDemand = d with { Allocation = d.Allocation! with { LotPercent=0 } } };
        Assert.Throws<ArgumentException>(()=>ScenarioValidation.Validate(s with
            { CapitalDemand = d with { Allocation = d.Allocation! with { LotPercent=101 } } }));
        var a = new GameSession(new(s));
        var b = new GameSession(new(off));
        a.AdvanceTo(120);
        var copy = CheckpointStore.Decode(CheckpointStore.Encode(a));
        a.AdvanceTo(300);
        b.AdvanceTo(300);
        copy.AdvanceTo(300);
        Assert.Equal(a.Engine.ComputeStateHash(), copy.Engine.ComputeStateHash());
        var content = s.Economy!.ProductionContent!;
        var trade = content.Trade!;
        bool different = false;
        foreach (var (withLots, without) in a.Engine.Inspect().CapitalDemand!.Periods.Zip(b.Engine.Inspect().CapitalDemand!.Periods))
        {
            Assert.Equal(without.TargetBaseMinor,withLots.TargetBaseMinor);
            Assert.InRange(withLots.OrderedBaseMinor,1,withLots.TargetBaseMinor);
            foreach (var (x,y) in withLots.Goods.Zip(without.Goods))
            {
                Assert.Equal(y.UnitPriceMinor,x.UnitPriceMinor);
                different |= x.DemandQuantity!=y.DemandQuantity;
                var import = content.Imports.Single(i=>i.ItemId==x.ItemId);
                var basis = s.Items.Single(i=>i.Id==x.ItemId).BasePriceMinor;
                Assert.True(x.UnitPriceMinor<trade.DeliveredPrice(basis,import,-trade.PriceSwingPercent));
            }
        }
        Assert.True(different);
        a.Engine.ValidateInvariants();
    }

    [Fact]
    public void SupportedBatchesFitAndAdvancedInputsRemainReal()
    {
        var basic = City();
        var full = City(true);
        Assert.Equal(6, StartingSpecializations.Eligible(basic).Count());
        Assert.Equal(8, StartingSpecializations.Eligible(full).Count());
        foreach (var direction in StartingSpecializations.Eligible(full))
        {
            Assert.True(StartingSpecializations.ChainReady(full,direction.IndustryId));
            var recipe = full.Recipes.Single(r=>r.Id==direction.RecipeId);
            var building = full.BuildingTypes!.Single(b=>b.Id==direction.IndustryId).Levels[0];
            long volume = recipe.Ingredients.Sum(i=>i.Quantity*full.Items.Single(x=>x.Id==i.ItemId).UnitVolume);
            var package = StartingSpecializations.Package(full,1,direction.IndustryId);
            Assert.InRange(volume*package.BatchCount,1,building.InputCapacity);
            Assert.True(package.OperatingMinor>0);
            if (direction.IndustryId is "machinery" or "electronics")
                Assert.True(recipe.Ingredients.Length>1);
            else
                Assert.True(volume<=full.Economy!.EnterpriseSupply!.CartCapacity);
        }
    }

    [Fact]
    public void AllVariantsUseCoreQuantitiesAndPayrollCarry()
    {
        var profile = RealEconomyV111.Create(Control()).World;
        var rules = profile.Rules;
        var workshop = rules.Workshops!;
        Assert.Equal(102,profile.Recipes.Length);
        foreach (var v in rules.ProductionContent!.Versions)
        {
            var r = profile.Recipes.Single(r=>r.Id==v.RecipeId);
            var expected = ScenarioValidation.RecipeVariant(profile.Recipes.Single(x=>x.Id==v.BaseRecipe),v.Version);
            Assert.Equal(expected.OutputQuantity,r.OutputQuantity);
            Assert.Equal(expected.Ingredients.ToArray(),r.Ingredients.ToArray());
            Assert.Equal(r.OutputQuantity,rules.Development!.Industries.SelectMany(i=>i.Products).Single(p=>p.RecipeId==r.Id).Quantity);
            Assert.Equal(workshop.Duration(r.BaseFullStaffTicks!.Value),r.FullStaffTicks);
            Assert.Equal(r.BaseFullStaffTicks.Value*workshop.ServiceMinorPerFullTick,r.EnergyPerBatchMinor);
            long paid=0;
            int carry=0;
            for (int tick=0;tick<r.FullStaffTicks;tick++)
            {
                var accrued=workshop.Accrue(5,r.RequiredStaff,carry);
                paid+=accrued.Paid;
                carry=accrued.Remainder;
            }
            Assert.Equal(333L*r.RequiredStaff*r.FullStaffTicks,100*paid+carry);
            Assert.Equal(paid+(carry>0?1:0),WorkshopRules.Payroll(workshop,5,r.RequiredStaff*r.FullStaffTicks));
        }
    }
}
