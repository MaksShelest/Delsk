using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public class E61RouteTests
{
    [Theory, InlineData(false,false), InlineData(true,false), InlineData(true,true)]
    public void InstalledInputMayWaitAcrossRecipeSwitch(bool paused, bool loaded)
    {
        var city=FreeTradeTests.City(9);
        var game=Fixtures.Session(city with
        {
            Labor=city.Labor! with {StepTicks=1,MobilityNumerator=1,MobilityDenominator=1},
            Buildings=[..city.Buildings!.Select(b=>b.Id==8?b with {Enabled=false}:b)]
        });
        var truck=FleetE1Tests.Buy(game,"sputnik20");
        Step(game,new(ActionKind.AssignVehicle,Enterprise:new(8),VehicleId:truck.Id));
        Move(game,new(99,6));
        Step(game,new(ActionKind.BuyImport,ItemId:"wire",Quantity:2));
        long pickup=game.Engine.ProductionContentOf(new(1))!.Pickup!.Value.Value;
        var plant=game.Engine.Observe(new(1)).OwnEnterprises.Single();
        var route=new Itinerary("Провод",[new([new(pickup,"wire",true)]),new([new(plant.InputId.Value,"wire",false)])]);
        var install=new GameAction(ActionKind.SetItinerary,VehicleId:truck.Id,Route:route);
        Step(game,install);
        if (loaded)
        {
            for (int i=0;i<350 && !game.Engine.EventsSince(0).Any(e=>e.Type=="RouteLoaded");i++) game.Step();
            Assert.Contains(game.Engine.EventsSince(0),e=>e.Type=="RouteLoaded");
        }
        if(paused) Step(game,new(ActionKind.SetItinerary,VehicleId:truck.Id,Enabled:false));
        game=Resume(game);
        Step(game,new(ActionKind.SetRecipe,Enterprise:new(8),RecipeId:"make_spare"));
        game=Resume(game);
        Assert.Equal(paused,game.Engine.ActiveRoute(truck.Id)!.Paused);
        Assert.Equal(0,Fixtures.Count(game,plant.InputId,"wire"));
        Assert.Equal(2,game.Engine.Inspect().Inventories.Sum(i=>Fixtures.Count(game,i.Id,"wire")));
        Step(game,install,accepted:false);
        if(paused) Step(game,new(ActionKind.SetItinerary,VehicleId:truck.Id,Enabled:true));
        game=Resume(game);
        Step(game,new(ActionKind.SetRecipe,Enterprise:new(8),RecipeId:plant.RecipeId));
        var continued=Resume(game);
        for(int i=0;i<400 && Fixtures.Count(game,plant.InputId,"wire")==0;i++) game.Step();
        Assert.True(Fixtures.Count(game,plant.InputId,"wire")>0,game.Engine.ActiveRoute(truck.Id)?.State);
        continued.AdvanceTo(game.Engine.Tick);
        Assert.Equal(game.Engine.ComputeStateHash(),continued.Engine.ComputeStateHash());
        Resume(game);
    }
}
