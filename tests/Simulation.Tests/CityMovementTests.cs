using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public class CityMovementTests
{
    private static readonly EconomyProfile Profile=RealEconomyV12.Create(
        VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));

    private static ScenarioDefinition Route(decimal speed)
    {
        var d=I1Fixture.Definition();
        return d with { Economy=d.Economy! with {Movement=MovementRules.Real.At(speed),Roads=Profile.World.Rules.Roads} };
    }

    [Theory]
    [InlineData("foot")]
    [InlineData("sputnik20")]
    [InlineData("vector200")]
    [InlineData("trakt_d1")]
    public void ForecastMatchesPhysicalArrivalAndResume(string mode)
    {
        long Travel(decimal speed)
        {
            var s=new GameSession(new(Route(speed)));
            long actor=mode is "foot" or "trakt_d1"?1:2;
            Cell start=new(6,1),end=new(126,1);
            if(mode=="foot")I1Fixture.Move(s,start,actor);
            else I1Fixture.Car(s,mode,actor,start);
            var view=s.Engine.ObserveController(new(actor),true);
            long eta=MovementTiming.PersonalTicks(view,start,end);
            I1Fixture.Step(s,new(ActionKind.MoveTo,Target:end),actor);
            long tick=s.Engine.Tick;
            s.AdvanceTo(tick+eta/2);
            var copy=CheckpointStore.Decode(CheckpointStore.Encode(s));
            s.AdvanceTo(tick+eta-1);
            Assert.True(s.Engine.Observe(new(actor)).Participant.Busy);
            s.Step();
            copy.AdvanceTo(tick+eta);
            Assert.Equal(copy.Engine.ComputeStateHash(),s.Engine.ComputeStateHash());
            Assert.False(s.Engine.Observe(new(actor)).Participant.Busy);
            Assert.Equal(end,s.Engine.Observe(new(actor)).Participant.Position);
            return eta;
        }
        Assert.Equal(MovementRules.Real,MovementRules.Real.At(1));
        long original=Travel(1);
        Assert.Equal(mode is "vector200" or "sputnik20"?54:160,original);
        Assert.Equal(mode is "vector200" or "sputnik20"?49:146,Travel(1.10m));
    }

    [Fact]
    public void ManualDistanceChangesWithFixedEconomicClock()
    {
        foreach(decimal speed in new[]{1m,1.10m})
        {
            var s=new GameSession(new(Route(speed)));
            s.SetTravelHeading(new(1),1,0);
            for(int n=0;n<40;n++)s.AdvanceTravelQuantum();
            var p=s.Engine.Observe(new(1)).Participant.Position;
            Assert.Equal(2500+(int)(3000*speed),p.X*1000+s.Engine.TravelOf(new(1)).OffsetX);
        }
        Assert.Throws<ArgumentException>(()=>MovementRules.Real.At(1.11m));
    }
}
