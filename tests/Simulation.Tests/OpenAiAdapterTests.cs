using System.Net;
using System.Text;
using System.Text.Json;
using Agents.Llm;
using Xunit;

namespace Simulation.Tests;

public class OpenAiAdapterTests
{
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }

    private static HttpResponseMessage Reply(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string Wrap(string? text, string finish = "stop") => JsonSerializer.Serialize(new
    {
        choices = new[] { new { finish_reason = finish, message = new { role = "assistant", content = text } } },
        usage = new { prompt_tokens = 20, completion_tokens = 14 }
    });

    [Theory]
    [InlineData("json-schema", "json_schema")]
    [InlineData("json-object", "json_object")]
    [InlineData("prompt", null)]
    public async Task SendsBoundedNonStreamingRequestAndUsesStrictParser(string format, string? type)
    {
        var request = ModelTestFixtures.Request();
        using var adapter = new OpenAiAdapter(new(Model: "local", Temperature: .2, Seed: 17, ResponseFormat: format),
            new Handler(async (http, token) =>
            {
                Assert.Equal(new Uri("http://127.0.0.1:8080/v1/chat/completions"), http.RequestUri);
                using var doc = JsonDocument.Parse(await http.Content!.ReadAsStringAsync(token));
                var payload = doc.RootElement;
                Assert.Equal("local", payload.GetProperty("model").GetString());
                Assert.Equal(17, payload.GetProperty("seed").GetInt32());
                Assert.Equal(512, payload.GetProperty("max_tokens").GetInt32());
                Assert.Equal(.2, payload.GetProperty("temperature").GetDouble());
                Assert.False(payload.GetProperty("stream").GetBoolean());
                Assert.Equal(request.Prompt, payload.GetProperty("messages")[0].GetProperty("content").GetString());
                if (type is null) Assert.False(payload.TryGetProperty("response_format", out _));
                else
                {
                    var setting = payload.GetProperty("response_format");
                    Assert.Equal(type, setting.GetProperty("type").GetString());
                    if (type == "json_schema")
                        Assert.False(setting.GetProperty("json_schema").GetProperty("schema").GetProperty("additionalProperties").GetBoolean());
                }
                return Reply(Wrap(ModelTestFixtures.Intent(request)));
            }));
        var reply = await adapter.CompleteAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal("Completed", reply.Outcome);
        Assert.Equal(20, reply.PromptTokens);
        Assert.Equal(14, reply.CompletionTokens);
        Assert.True(StrictIntentParser.TryParse(reply.Text, request, out _, out _));
    }

    [Theory]
    [InlineData("optionId", "unlisted", "UnknownOption")]
    [InlineData("actorId", "99", "DecisionIdentityMismatch")]
    [InlineData("decisionId", "wrong", "DecisionIdentityMismatch")]
    [InlineData("extra", "true", "InvalidIntent")]
    public async Task SuccessfulHttpEnvelopeCannotBypassIntentChecks(string field, string value, string reason)
    {
        var request = ModelTestFixtures.Request();
        var intent = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(ModelTestFixtures.Intent(request))!;
        intent[field] = field is "actorId" or "extra" ? JsonSerializer.Deserialize<JsonElement>(value) : JsonSerializer.SerializeToElement(value);
        using var adapter = new OpenAiAdapter(new(Model: "local"), new Handler((_, _) =>
            Task.FromResult(Reply(Wrap(JsonSerializer.Serialize(intent))))));
        var reply = await adapter.CompleteAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal("Completed", reply.Outcome);
        Assert.False(StrictIntentParser.TryParse(reply.Text, request, out _, out string actual));
        Assert.Equal(reason, actual);
    }

    [Theory]
    [InlineData(302, "ModelHttpError")]
    [InlineData(503, "ModelHttpError")]
    [InlineData(200, "InvalidModelResponse")]
    public async Task HttpOrMalformedEnvelopeIsDiagnosed(int status, string outcome)
    {
        using var adapter = new OpenAiAdapter(new(Model: "local"), new Handler((_, _) =>
            Task.FromResult(Reply("bad JSON", (HttpStatusCode)status))));
        Assert.Equal(outcome, (await adapter.CompleteAsync(ModelTestFixtures.Request(), TestContext.Current.CancellationToken)).Outcome);
    }

    [Theory]
    [InlineData("http://example.org/")]
    [InlineData("http://127.0.0.1:8080/?token=secret")]
    [InlineData("http://user@localhost/")]
    public void RejectsRemoteAndSecretBearingEndpoint(string endpoint) =>
        Assert.Throws<ArgumentException>(() => new OpenAiAdapter(new(Endpoint: endpoint, Model: "local")));

    [Fact]
    public async Task LimitsCancelsAndProbesModel()
    {
        var request = ModelTestFixtures.Request();
        var token = TestContext.Current.CancellationToken;
        using var large = new OpenAiAdapter(new(Model: "local"), new Handler((_, _) => Task.FromResult(Reply(new string('x', 65537)))));
        Assert.Equal("ResponseTooLarge", (await large.CompleteAsync(request, token)).Outcome);
        using var capped = new OpenAiAdapter(new(Model: "local"), new Handler((_, _) => Task.FromResult(Reply(Wrap("", "length")))));
        Assert.Equal("TokenLimitExceeded", (await capped.CompleteAsync(request, token)).Outcome);
        using var empty = new OpenAiAdapter(new(Model: "local"), new Handler((_, _) => Task.FromResult(Reply(Wrap("")))));
        Assert.Equal("EmptyModelResponse", (await empty.CompleteAsync(request, token)).Outcome);
        using var blocked = new OpenAiAdapter(new(Model: "local"), new Handler(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Reply("{}");
        }));
        using var deadline = new CancellationTokenSource(30);
        Assert.Equal("Cancelled", (await blocked.CompleteAsync(request, deadline.Token).WaitAsync(TimeSpan.FromSeconds(2), token)).Outcome);
        Assert.Equal("AvailabilityTimeout", await blocked.CheckAvailabilityAsync(deadline.Token));
        using var missing = new OpenAiAdapter(new(Model: "local"), new Handler((message, _) =>
        {
            Assert.Equal(new Uri("http://127.0.0.1:8080/v1/models"), message.RequestUri);
            return Task.FromResult(Reply("{\"data\":[{\"id\":\"other\"}]}"));
        }));
        Assert.Equal("ModelMissing", await missing.CheckAvailabilityAsync(token));
    }
}
