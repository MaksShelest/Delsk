using System.Text.Json;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public class NegotiationDemoTests
{
    [Fact]
    public void AutonomousCounterofferClosesAndPaysWithoutExposingTheTermsToTheObserver()
    {
        var scenario = JsonSerializer.Deserialize<ScenarioDefinition>(OrdinaryNewGameTests.Text("negotiation-demo.json"), SimulationJson.Options)!;
        var controllers = JsonSerializer.Deserialize<AutonomousConfiguration>(OrdinaryNewGameTests.Text("negotiation-demo-controllers.json"), SimulationJson.Options)!;
        var session = new GameSession(new SimulationEngine(scenario));
        session.AttachControllers(controllers.Npcs.Select(npc =>
            new AlgorithmicController(npc with { HumanActorId = controllers.HumanActorId },
                AlgorithmicController.RuntimeSeed(scenario.Seed, npc.ActorId), scenario.Participants.Select(p => p.Id))));
        var engine = session.Engine;
        session.AdvanceTo(1);
        Assert.Empty(engine.Observe(new(1)).Negotiations);
        Assert.Empty(engine.ObserveController(new(1)).Negotiations);
        Assert.Single(engine.Observe(new(2)).Negotiations);
        Assert.Single(engine.Observe(new(3)).Negotiations);
        session.AdvanceTo(controllers.FinalTick);

        var thread = Assert.Single(engine.InspectNegotiations());
        Assert.Equal(NegotiationStatus.Accepted, thread.Status);
        Assert.Equal(new long[] { 300, 360 }, thread.Revisions.Select(r => r.Terms.UnitPriceMinor));
        Assert.Equal(new long[] { 2, 3 }, thread.Revisions.Select(r => r.ProposedBy.Value));
        var accepted = Assert.Single(session.CommandTape, c => c.Command.Action.Kind == ActionKind.AcceptTrade);
        Assert.Equal(2, accepted.AuthenticatedActor.Value);
        Assert.Equal(thread.Id, accepted.Command.Action.NegotiationId);
        Assert.Equal(2, accepted.Command.Action.NegotiationVersion);
        Assert.DoesNotContain(session.CommandTape, c => c.AuthenticatedActor.Value == 1 ||
            (c.SubmittedAtTick < thread.ClosedTick && c.Command.Action.Kind == ActionKind.CreateBuyOffer));
        Assert.DoesNotContain(engine.PublicEventsSince(0), e => e.Type == "TradeNegotiationChanged");

        var delivery = Assert.Single(engine.Inspect().DeliveryContracts);
        Assert.Equal(thread.ContractId, delivery.Id);
        Assert.Equal(thread.Id, delivery.NegotiationId);
        Assert.Equal("Fulfilled", delivery.Status);
        Assert.Equal(8, delivery.DeliveredQuantity);
        Assert.Equal(2880, delivery.PaidMinor);
        Assert.Equal(delivery.PaidMinor, engine.Ledger().Where(l => l.Reason == "DeliveryPayment").Sum(l => l.AmountMinor));
        Assert.Equal(8, engine.Inspect().Flows.Single(f => f.ItemId == "flour").Produced);
        Assert.Equal(22880, engine.Observe(new(3)).Account.BalanceMinor);
        engine.ValidateInvariants();
        Assert.Equal(engine.ComputeStateHash(), GameSession.Replay(scenario, session.CommandTape, engine.Tick).Engine.ComputeStateHash());
    }
}
