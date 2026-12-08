namespace Agents.Llm;

internal static class ModelIntentSchema
{
    internal static object For(ModelRequest request) =>
        new
        {
            type = "object", additionalProperties = false,
            required = new[] { "decisionId", "actorId", "observationVersion", "sessionEpoch", "optionId", "reasonSummary" },
            properties = new
            {
                decisionId = new { type = "string", @enum = new[] { request.DecisionId } },
                actorId = new { type = "integer", @enum = new[] { request.ActorId } },
                observationVersion = new { type = "integer", @enum = new[] { request.ObservationVersion } },
                sessionEpoch = new { type = "integer", @enum = new[] { request.SessionEpoch } },
                optionId = new { type = "string", @enum = request.Options.Select(p => p.Id).ToArray() },
                reasonSummary = new { type = "string", maxLength = 256 }
            }
        };
}
