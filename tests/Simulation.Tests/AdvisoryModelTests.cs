using System.Net;
using System.Text;
using System.Text.Json;
using Agents.Algorithmic;
using Agents.Llm;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class AdvisoryModelTests
{
    private static AlgorithmicController Baseline(ScenarioDefinition scenario) =>
        new(new(1, "wood", TradeEnabled: false, PoliticsEnabled: false), 42, scenario.Participants.Select(p => p.Id));

    private static (GameSession Session, ModelRuntime Runtime) Start(ILocalModelAdapter adapter, int timeout, int ttl = 240)
    {
        var scenario = Fixtures.Cycle();
        var defaults = LocalGameModel.Default;
        var config = defaults with { Runtime = new(3, timeout), Policy = defaults.Policy with { DecisionTtlTicks = ttl } };
        var runtime = new ModelRuntime(adapter, [1], config.Runtime, advisory: true);
        var session = Fixtures.Session(scenario);
        session.AttachControllers([new HybridController(Baseline(scenario), runtime, gameModel: config)]);
        return (session, runtime);
    }

    [Fact]
    public async Task OrdinaryClockAndCommandsContinueDuringTwentySecondHttpTimeout()
    {
        var response = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var provider = new OllamaAdapter(LocalGameModel.Default.Adapter,
            new HttpFixture(async (_, token) => { entered.TrySetResult(); return await response.Task.WaitAsync(token); }));
        var (session, runtime) = Start(provider, 20_000);
        using var owned = runtime;
        var scheduler = new TickScheduler(session, controllerBarrier: () => session.WaitingForModel);
        scheduler.AdvanceElapsed(TimeSpan.FromSeconds(1));
        var token = TestContext.Current.CancellationToken;
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
        for (int tick = 2; tick <= 21; tick++)
        {
            scheduler.AdvanceElapsed(TimeSpan.FromSeconds(1));
            Assert.Equal(tick, session.Engine.Tick);
            Assert.False(session.WaitingForModel);
            await Task.Delay(TimeSpan.FromSeconds(1), token);
        }
        await ModelTestFixtures.Until(() => runtime.ActiveRequests == 0);
        scheduler.AdvanceElapsed(TimeSpan.FromSeconds(1));
        Assert.Contains(session.ControllerTurns, t => t.Decision.ModelTrace?.ReasonCode == "HttpTimeout");

        var scenario = Fixtures.Cycle();
        var control = Fixtures.Session(scenario);
        control.AttachControllers([Baseline(scenario)]);
        control.AdvanceTo(22);
        Assert.NotEmpty(session.CommandTape);
        Assert.Equal(control.CommandTape, session.CommandTape);
        Assert.Equal(control.Engine.ComputeStateHash(), session.Engine.ComputeStateHash());
        Assert.Equal(session.Engine.ComputeStateHash(),
            GameSession.Replay(session.Engine.Configuration(), session.CommandTape, 22).Engine.ComputeStateHash());
    }

    [Theory]
    [InlineData("ModelUnavailable")]
    [InlineData("DecisionIdentityMismatch")]
    public async Task FailedResponseIsObservedWithoutWaiting(string reason)
    {
        using var provider = new OllamaAdapter(LocalGameModel.Default.Adapter, new HttpFixture((_, _) =>
            Task.FromResult(reason == "ModelUnavailable" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) :
                Answer("{\"decisionId\":\"wrong\",\"actorId\":1,\"observationVersion\":0,\"sessionEpoch\":1,\"optionId\":\"wrong\",\"reasonSummary\":\"test\"}"))));
        var (session, runtime) = Start(provider, 1_000);
        using var owned = runtime;
        session.Step();
        await ModelTestFixtures.Until(() => runtime.ActiveRequests == 0);
        session.AdvanceTo(5);
        var trace = Assert.Single(session.ControllerTurns.Select(t => t.Decision.ModelTrace),
            t => t?.Resolution == "FallbackResolved");
        Assert.Equal(reason, trace!.ReasonCode);
        Assert.NotNull(trace.AdviceTiming!.ReplyObservedTick);
        Assert.NotEmpty(session.CommandTape);
    }

    [Fact]
    public async Task RestoringActiveAdviceAfterEarliestApplyDiscardsOldReply()
    {
        var reply = new TaskCompletionSource<ModelReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var adapter = new TestModelAdapter((_, _) => reply.Task);
        var (session, runtime) = Start(adapter, 2_000);
        using var owned = runtime;
        session.AdvanceTo(8);
        await ModelTestFixtures.Until(() => !adapter.Calls.IsEmpty);
        var load = CheckpointStore.Decode(CheckpointStore.Encode(session));
        load.RestoreControllers(c => HybridController.Restore(c, runtime));
        load.Step();
        Assert.Contains(load.ControllerTurns, t => t.Decision.ModelTrace?.ReasonCode == "SessionRestored");
        reply.SetResult(new(ModelTestFixtures.Intent(adapter.Calls.Single())));
        await ModelTestFixtures.Completed(runtime, adapter);
        load.AdvanceTo(15);
        Assert.DoesNotContain(load.ControllerTurns, t => t.Decision.ModelTrace?.Resolution == "ModelResolved");
        Assert.Equal(load.CommandTape.Length, load.CommandTape.Select(t => t.Command.CommandId).Distinct().Count());
    }

    private static HttpResponseMessage Answer(string answer) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new
        { done = true, message = new { role = "assistant", content = answer }, prompt_eval_count = 187, eval_count = 75 }),
            Encoding.UTF8, "application/json")
    };

    private sealed class HttpFixture(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/chat", request.RequestUri!.AbsolutePath);
            return send(request, cancellationToken);
        }
    }
}
