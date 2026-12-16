using System.Text;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

public sealed class CityPlanningTests
{
    [Theory]
    [InlineData(0, 60, 12, 1, 6)]
    [InlineData(0, 61, 12, 1, 7)]
    [InlineData(0, 60, 12, 2, 11)]
    [InlineData(0, 200, 12, 3, 12)]
    [InlineData(0, 0, 12, 1, 2)]
    [InlineData(4, 200, 12, 3, 4)]
    public void AdaptiveBufferAccountsForConcurrentConsumption(int fixedBatches,int lead,int cycle,int lines,int target)
    {
        Assert.Equal(target, AlgorithmicController.CityBuffer(new(fixedBatches),lead,cycle,lines));
    }

    [Fact]
    public void LocalBidLeavesPayrollAndStillComparesPersonalHaulAndPriceCap()
    {
        Assert.Equal(0,AlgorithmicController.ReorderCeiling(16,500,500,5,80,75));
        Assert.Equal(40,AlgorithmicController.ReorderCeiling(16,2040,564,5,40,75));
        Assert.Equal(74,AlgorithmicController.ReorderCeiling(16,2040,564,5,95,75));
        Assert.Equal(60,AlgorithmicController.ReorderCeiling(16,2040,564,5,95,60));
    }

    [Fact]
    public void UnfundedBreadIsDiscountedWithoutCountingTheSameBatchTwice()
    {
        Assert.Equal(1687,AlgorithmicController.BakeryProceeds(50,0,49,0,45));
        Assert.Equal(2282,AlgorithmicController.BakeryProceeds(50,8,49,65,45));
        Assert.Equal(2450,AlgorithmicController.BakeryProceeds(50,75,49,65,45));
    }

    [Fact]
    public void InitialAidAndFormerRulesSurviveNewConstructionDemand()
    {
        var control = VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());
        var old = RealEconomyV12.Create(control);
        var city = RealEconomyV13.Create(control);
        var oldJson = Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(old));
        Assert.DoesNotContain("cityPlanning",oldJson);
        Assert.DoesNotContain("curbsideDelivery",oldJson);
        Assert.True(city.World.Rules.EnterpriseSupply!.CityPlanning);
        Assert.True(city.World.Rules.EnterpriseSupply!.CurbsideDelivery);
        foreach (var b in city.World.BuildingTypes.Where(b => b.Kind == BuildingKind.Production))
        {
            var previous = old.World.BuildingTypes.Single(t => t.Id == b.Id);
            Assert.Equal(previous.Levels[0].Materials,b.Levels[0].Materials);
            Assert.Contains(b.Levels[1].Materials,m => m.ItemId == "gravel");
            foreach (var level in b.Levels.Skip(1))
            {
                foreach (var part in level.Materials)
                    Assert.Contains(city.World.Rules.ProductionContent!.Imports,p => p.ItemId == part.ItemId);
                long volume = level.Materials.Sum(m => m.Quantity*city.World.Items.Single(i => i.Id == m.ItemId).UnitVolume);
                Assert.InRange(volume,1,b.Levels[level.Level-2].InputCapacity);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyPublicEdgeAdmitsTheActualSupplierAndTransferStillNeedsTime(bool edge)
    {
        var d = ContinuousSupplyTests.City(new(ReviewTicks:1));
        var s = new GameSession(new(d with
        {
            Economy = d.Economy! with { EnterpriseSupply = d.Economy!.EnterpriseSupply! with { CurbsideDelivery=edge } }
        }));
        var actor = new ParticipantId(2);
        var tree = d.ResourceNodes.First(n => n.ItemId == "wood" && n.Rules!.Public);
        Move(s,tree.Position,2);
        Step(s,new(ActionKind.Harvest,ItemId:"wood",Quantity:8),actor:2);
        Idle(s,2);
        var mill = Assert.Single(s.Engine.Inspect().Enterprises);
        var pos = Inventory(s,mill.InputId).Position;
        var publicCells = s.Engine.ObserveController(actor,true).Map.MovementPublicRoad;
        var gates = publicCells.Where(c => Math.Abs(c.X-pos.X)+Math.Abs(c.Z-pos.Z)==1).ToArray();
        Assert.NotEmpty(gates);
        Move(s,gates[0],2);
        Step(s,new(ActionKind.CreateBuyOffer,ItemId:"wood",Quantity:8,UnitPriceMinor:100,Destination:mill.InputId));
        var offer = Assert.Single(s.Engine.Inspect().BuyOffers);
        Step(s,new(ActionKind.AcceptDeliveryQuantity,BuyOfferId:offer.Id,Quantity:8),actor:2);
        s.AdvanceTo(Assert.Single(s.Engine.Inspect().BuyOffers).CutoffTick!.Value);
        var contract = Assert.Single(s.Engine.Inspect().DeliveryContracts);
        var give = new GameAction(ActionKind.DeliverContract,ContractId:contract.Id,Quantity:8);
        var access = s.Engine.AccessFor(actor,give);
        Assert.Equal(edge,access.Allowed);
        Assert.Contains(pos,access.Locations);
        Assert.Equal(edge ? gates.Length+1 : 1,access.Locations.Length);
        Assert.All(access.Locations,c => Assert.True(pos==c || gates.Contains(c)));
        Assert.False(s.Engine.AccessFor(new(3),give).Allowed);
        Step(s,give,actor:2,accepted:edge);
        Assert.DoesNotContain(s.Engine.Ledger(),x => x.Reason=="DeliveryPayment");
        MobileEquipmentI4Tests.Exact(s);
        Idle(s,2);
        Assert.Equal(edge ? 800 : 0,Assert.Single(s.Engine.Inspect().DeliveryContracts).PaidMinor);
        Assert.Equal(edge ? 0 : 8,Fixtures.Count(s,Carrier(s,2),"wood"));
    }
}
