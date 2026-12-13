using System.Text.Json;
using System.Text.Json.Serialization;

namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Только представление для хеша данного мира. В checkpoint остаются обычные LedgerRecord.
    private LedgerHash? _ledgerHash;

    [JsonConverter(typeof(LedgerWriter))]
    private sealed class LedgerHash(List<LedgerEntry> entries)
    {
        public readonly List<LedgerEntry> Entries = entries;
        public readonly List<(LedgerEntry Entry, byte[] Json)> Prefix = [];
        public int Bytes;
    }

    private sealed class LedgerWriter : JsonConverter<LedgerHash>
    {
        public override LedgerHash Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, LedgerHash journal, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            for (int i = 0; i < journal.Entries.Count; i++)
            {
                var item = journal.Entries[i];
                // Запись неизменяема. Даже после замены списка при восстановлении
                // совпадение номера или длины журнала не даёт права взять старые байты.
                if (i < journal.Prefix.Count && ReferenceEquals(journal.Prefix[i].Entry, item))
                {
                    writer.WriteRawValue(journal.Prefix[i].Json, skipInputValidation: true);
                    continue;
                }
                var record = new LedgerRecord(item.Tick, new(item.DebitAccount), new(item.CreditAccount), item.AmountMinor, item.Reason);
                if (i == journal.Prefix.Count && journal.Bytes < 8 * 1024 * 1024)
                {
                    byte[] json = JsonSerializer.SerializeToUtf8Bytes(record, options);
                    journal.Prefix.Add((item, json));
                    journal.Bytes += json.Length;
                    writer.WriteRawValue(json, skipInputValidation: true);
                }
                else JsonSerializer.Serialize(writer, record, options);
            }
            writer.WriteEndArray();
        }
    }
}
