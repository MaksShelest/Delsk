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

    [Theory]
    [InlineData("AdjustWage", true)]
    [InlineData("ResumeProduction", false)]
    public async Task FastAdviceIsReplannedAtABoundaryAndAppliedThroughCore(string goal, bool accepted)
    {
        var adapter = new TestModelAdapter((request, _) => Task.FromResult(new ModelReply(
            ModelTestFixtures.Intent(request, request.Options.Single(option => option.Goal == goal).Id))));
        var (session, runtime) = Start(adapter, 1_000);
        using var owned = runtime;
        session.Step();
        await ModelTestFixtures.Completed(runtime, adapter);
        session.Step();
        var applied = Assert.Single(session.ControllerTurns.Where(t => t.Decision.ModelTrace is { Resolution: not "Requested" })
            .Select(t => (t.Tick,t.Decision.ModelTrace,t.CommandIds)));
        Assert.True(applied.Tick >= applied.ModelTrace!.ApplyTick - 1);
        Assert.Equal(accepted ? "Accepted" : "StaleRelevantState", applied.ModelTrace.ReasonCode);
        if (accepted)
        {
            string id = Assert.Single(applied.CommandIds);
            Assert.Equal(ResultStatus.Accepted, session.Engine.Result(id)!.Status);
            Assert.Single(session.CommandTape, command => command.Command.CommandId == id);
        }
    }

    [Fact]
    public async Task AdvisoryQueueAdmitsByDeadlineAndDrainsWithoutAnotherWorldTick()
    {
        var adapter = new TestModelAdapter((request, _) => Task.FromResult(new ModelReply(ModelTestFixtures.Intent(request))));
        using var runtime = new ModelRuntime(adapter, [1, 2, 3], new(1, 1_000), advisory: true);
        runtime.Bind("s1",1);
        var first = ModelTestFixtures.Request(1) with { ExpiresTick = 25 };
        var urgent = ModelTestFixtures.Request(2) with { ExpiresTick = 10 };
        var rejected = ModelTestFixtures.Request(3) with { ExpiresTick = 30 };
        foreach (var request in new[] { first, urgent, rejected }) Assert.True(runtime.Enqueue(request));
        runtime.ProgressWaiting();
        Assert.Equal(0, runtime.ActiveRequests);
        runtime.Pump(0);
        await ModelTestFixtures.Completed(runtime, adapter, 2);
        Assert.Equal(new[] { urgent, first }, adapter.Calls);
        Assert.Equal("QueueFull", runtime.Peek(rejected)!.Outcome);
        Assert.NotNull(runtime.Peek(first)!.QueueMilliseconds);
    }

    [Fact]
    public void AdvisoryPromptUsesOnlyBoundedOwnContextAndAdvertisedGoals()
    {
        var scenario = Fixtures.Cycle();
        var player = new SimulationEngine(scenario).ObserveController(new(1));
        var controller = Baseline(scenario);
        var choices = controller.AdvisoryOptions(player);
        var context = new ControllerSessionContext("s1", 1, 0, false);
        var advisory = ModelPrompt.BuildAdvisory(player, choices, "s1:model:1:1", context,
            LocalGameModel.Default.Policy, "initial", "Choose");
        var original = ModelPrompt.Build(player, choices, "s1:model:1:1", context, new(), "initial", "");
        Assert.NotEmpty(choices);
        Assert.True(Encoding.UTF8.GetByteCount(advisory.Prompt) < Encoding.UTF8.GetByteCount(original.Prompt));
        using var json = JsonDocument.Parse(advisory.Prompt.Split('\n', 2)[1]);
        Assert.Equal(1, json.RootElement.GetProperty("actorId").GetInt64());
        Assert.False(json.RootElement.TryGetProperty("context", out _));
        Assert.Equal(choices.Length, json.RootElement.GetProperty("options").GetArrayLength());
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
