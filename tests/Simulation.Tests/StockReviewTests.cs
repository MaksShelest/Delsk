using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;

namespace Simulation.Tests;

public sealed partial class CityDevelopmentTests
{
    [Fact]
    public void StockReviewHasIndependentControllerIdentity()
    {
        var old = new EntrepreneurController(Settings,"V18").Capture();
        Assert.DoesNotContain("stockReview",old.StateJson);
        var saved = new EntrepreneurController(Settings,"V19").Capture();
        Assert.Equal(EntrepreneurController.StockKind,saved.Kind);
        Assert.Equal(saved.StateJson,AlgorithmPolicies.Restore(saved).Capture().StateJson);
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(saved with {Kind=old.Kind}));
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(old with {Kind=saved.Kind}));
    }

    [Fact]
    public void CapacityReviewDoesNotLoadAsStockOrDevelopment()
    {
        var controller=new EntrepreneurController(Settings,"V20");
        var saved=controller.Capture();
        Assert.Equal(EntrepreneurController.CapacityKind,saved.Kind);
        Assert.True(controller.Memory.Portfolio!.CapacityReview);
        Assert.False(controller.Memory.Portfolio.StockReview);
        Assert.Equal(saved.StateJson,AlgorithmPolicies.Restore(saved).Capture().StateJson);
        foreach (var generation in new[]{"V18","V19"})
        {
            var old=new EntrepreneurController(Settings,generation).Capture();
            Assert.DoesNotContain("capacityReview",old.StateJson);
            Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(saved with {Kind=old.Kind}));
            Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(old with {Kind=saved.Kind}));
        }
    }

    [Theory]
    [InlineData("V18",5,0)]
    [InlineData("V19",0,0)]
    [InlineData("V19",5,5)]
    public void StockReviewOnlyOffersUnreservedStockToFundedBuyers(string generation,long funded,long expected)
    {
        var session = new GameSession(new(Start("food",3,economy:DevelopmentProfile())));
        var agent = new EntrepreneurController(Settings,generation);
        // Изолированный снимок продавца. У покупателя есть лишь публичная заявка.
        var raw = session.Engine.ObserveController(agent.Actor,true);
        var output = Assert.Single(raw.Enterprises).OutputId;
        var o = raw with
        {
            CapitalOffers=[],
            Inventories=[..raw.Inventories.Select(i=>i.Id==output
                ? i with {Stock=[new("flour",20,7)]} : i)],
            Retail=raw.Retail! with {Demand=[new(2,"flour",20,600,0,false,funded)]}
        };
        var b = new Business(o,Settings,agent.Memory);
        var l = Assert.Single(b.Lines);
        b.Lines[0]=l with { Recipe=o.Map.Recipes.First(r=>r.Id=="bake_bread") };
        var options = new Options(b,null);
        LivingStrategy.Review(b,options,b.Living!);
        var offers=options.Candidates.Where(p=>p.Details.Constraint=="PreviousStock").ToArray();
        if (expected==0) { Assert.Empty(offers); return; }
        var offer=Assert.Single(Assert.Single(offers).Steps);
        Assert.Equal(ActionKind.OfferWholesale,offer.Kind);
        Assert.Equal("flour",offer.ItemId);
        Assert.Equal(expected,offer.Quantity);
        Assert.Equal(13-expected,offer.Wholesale!.Keep);
    }
}
