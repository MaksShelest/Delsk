using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public class E61HashTests
{
    [Fact]
    public void OrdinalBlocksSplitWithPendingCommandsAndRestore()
    {
        var game=Fixtures.Session();
        for(int i=1;i<=180;i++)
        {
            game.Send(new(i%2+1),new(ActionKind.Harvest,ItemId:"absent",Quantity:1));
            if(i%5==0) game.Step();
            if(i==99) game=CheckpointStore.Decode(CheckpointStore.Encode(game));
            var engine=game.Engine;
            Assert.Equal(engine.ComputeStateHash(engine.Inspect(),cached:false), engine.ComputeStateHash());
        }
    }
}
