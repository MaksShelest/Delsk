using System.Text.Json;
using System.Text.Json.Serialization;
using Simulation.Core;

namespace Simulation.Hosting;

// Только конверт 3. Порядок всех 13 полей зафиксирован форматом, включая null.
// Экспорт событий, канонические байты мира и старые конверты используют обычные объекты.
internal sealed class CheckpointEventConverter : JsonConverter<SimulationEvent>
{
    public override void Write(Utf8JsonWriter w, SimulationEvent e, JsonSerializerOptions options)
    {
        w.WriteStartArray();
        w.WriteNumberValue(e.Sequence);
        w.WriteNumberValue(e.Tick);
        w.WriteNumberValue(e.Phase);
        w.WriteStringValue(e.Type);
        if (e.ActorId is { } actor) w.WriteNumberValue(actor.Value);
        else w.WriteNullValue();
        w.WriteNumberValue(e.EntityId);
        w.WriteStringValue(e.ItemId);
        w.WriteNumberValue(e.Quantity);
        w.WriteNumberValue(e.AmountMinor);
        w.WriteStringValue(e.ReasonCode);
        w.WriteStringValue(e.CommandId);
        JsonSerializer.Serialize(w,e.Support,options);
        JsonSerializer.Serialize(w,e.Negotiation,options);
        w.WriteEndArray();
    }

    public override SimulationEvent Read(ref Utf8JsonReader r, Type type, JsonSerializerOptions options)
    {
        if (r.TokenType != JsonTokenType.StartArray) throw new JsonException();
        r.Read(); long sequence = r.GetInt64();
        r.Read(); long tick = r.GetInt64();
        r.Read(); int phase = r.GetInt32();
        r.Read(); string kind = r.GetString() ?? throw new JsonException();
        r.Read(); ParticipantId? actor = r.TokenType == JsonTokenType.Null ? null : new(r.GetInt64());
        r.Read(); long id = r.GetInt64();
        r.Read(); string item = r.GetString() ?? throw new JsonException();
        r.Read(); long quantity = r.GetInt64();
        r.Read(); long money = r.GetInt64();
        r.Read(); string reason = r.GetString() ?? throw new JsonException();
        r.Read(); string? command = r.GetString();
        r.Read(); var support = JsonSerializer.Deserialize<SupportEventData>(ref r,options);
        r.Read(); var negotiation = JsonSerializer.Deserialize<TradeNegotiation>(ref r,options);
        if (!r.Read() || r.TokenType != JsonTokenType.EndArray) throw new JsonException();
        return new(sequence,tick,phase,kind,actor,id,item,quantity,money,reason,command,support,negotiation);
    }
}
