using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Agents.Llm;
using Xunit;

namespace Simulation.Tests;

public class ModelLifecycleTests
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }

    private static HttpResponseMessage Reply(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task GameAndSeriesShareOneEndpointAndOnlyLastConsumerMayUnload()
    {
        int unloads = 0;
        var settings = new OllamaSettings("http://127.0.0.1:28401/", "delsk-test", Lifecycle: new(true, true));
        using var game = new OllamaAdapter(settings, new Handler((_, _) => throw new InvalidOperationException()), trackUse: true);
        using var series = new OllamaAdapter(settings with { Endpoint = "http://localhost:28401/" }, new Handler(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/generate")
            {
                unloads++;
                using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal(0, payload.RootElement.GetProperty("keep_alive").GetInt32());
                Assert.Equal("delsk-test", payload.RootElement.GetProperty("model").GetString());
                return Reply("{}");
            }
            Assert.Equal("/api/ps", request.RequestUri.AbsolutePath);
            return Reply("{\"models\":[]}");
        }), trackUse: true);
        Assert.True(game.Retain());
        Assert.True(series.Retain());
        var first = await game.CloseUsageAsync("GameExit", 0, true);
        Assert.Equal("OtherDelskConsumersOrLeaseUnavailable", first.Outcome);
        Assert.Equal(0, unloads);
        var last = await series.CloseUsageAsync("SeriesCompleted", 1, true);
        Assert.Equal("NoLongerListed", last.Outcome);
        Assert.False(last.Loaded);
        Assert.Equal(1, last.CancelledRequests);
        Assert.Equal(last, await series.CloseUsageAsync("DuplicateExit", 0, true));
        Assert.Equal(1, unloads);
    }

    [Fact]
    public async Task PauseAndSharedRuntimeNeverRequestUnload()
    {
        using var adapter = new OllamaAdapter(new("http://127.0.0.1:28402/", Lifecycle: new(false, true)),
            new Handler((_, _) => throw new InvalidOperationException("Unexpected unload")), trackUse: true);
        Assert.True(adapter.Retain());
        Assert.True(adapter.Retain()); // Повторное использование в том же мире держит один дескриптор.
        var result = await adapter.CloseUsageAsync("WorldChanged", 0, true);
        Assert.Equal("SharedRuntime", result.Outcome);
        adapter.Dispose();
        adapter.Dispose();
    }

    [Fact]
    public async Task RouterCapabilityProbeDoesNotSendUnloadToPlainOpenAiServer()
    {
        using var adapter = new OpenAiAdapter(new("http://127.0.0.1:28403/", "test", Lifecycle: new(true, true)), new Handler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/models", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Reply("{}", HttpStatusCode.NotFound));
        }), trackUse: true);
        Assert.True(adapter.Retain());
        var result = await adapter.CloseUsageAsync("RunCompleted", 0, true);
        Assert.Equal("UnloadUnsupported", result.Outcome);
        Assert.Null(result.Loaded);
    }

    [Fact]
    public async Task RouterUnloadConfirmsStateOfTheExactModel()
    {
        bool loaded = true;
        using var adapter = new OpenAiAdapter(new("http://127.0.0.1:28405/", "test", Lifecycle: new(true, true)), new Handler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                Assert.Equal("/models/unload", request.RequestUri!.AbsolutePath);
                using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal("test", doc.RootElement.GetProperty("model").GetString());
                loaded = false;
                return Reply("{\"success\":true}");
            }
            return Reply(JsonSerializer.Serialize(new{data=new[]{new{id="test", status=new{value=loaded?"loaded":"unloaded"}}}}));
        }), trackUse: true);
        Assert.True(adapter.Retain());
        Assert.Equal("NoLongerListed", (await adapter.CloseUsageAsync("GameExit", 0, true)).Outcome);
    }

    [Fact]
    public async Task TimeoutIsBoundedAndNeverClaimsVramWasFreed()
    {
        using var adapter = new OllamaAdapter(new("http://127.0.0.1:28404/", Lifecycle: new(true, true)),
            new Handler(async (_, token) => { await Task.Delay(Timeout.InfiniteTimeSpan, token); return Reply("{}"); }), trackUse: true);
        Assert.True(adapter.Retain());
        var result = await adapter.CloseUsageAsync("RunCancelled", 0, true).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal("UnloadTimeout", result.Outcome);
        Assert.Null(result.Loaded);
    }

    private sealed class BlockedInference : ILocalModelAdapter
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<ModelReply> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new(null);
        }
    }

    [Fact]
    public async Task StopCancelsActiveAndQueuedWorkOnce()
    {
        var adapter = new BlockedInference();
        using var runtime = new ModelRuntime(adapter, [2,3], new(2, 10000));
        var request = ModelTestFixtures.Request(2);
        runtime.Bind(request.SessionId, request.SessionEpoch);
        Assert.True(runtime.Enqueue(request));
        Assert.True(runtime.Enqueue(request with { ActorId = 3, DecisionId = "queued" }));
        runtime.Pump(0);
        await adapter.Started.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        var drain = runtime.Stop();
        Assert.Equal(2, drain.Cancelled);
        Assert.Same(drain, runtime.Stop());
        Assert.True(await drain.WaitAsync());
        Assert.False(runtime.Enqueue(request));
    }
}
