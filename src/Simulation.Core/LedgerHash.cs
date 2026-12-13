using System.Text.Json;
using System.Text.Json.Serialization;

namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Только представление для хеша данного мира. В checkpoint остаются исходные записи.
    private const int CacheLimit = 8 * 1024 * 1024;
    private readonly ArrayPrefix _ledgerHash = new();
    private readonly OrderedRows<CommandEnvelope> _commandsHash = new();
    private readonly OrderedRows<CommandResult> _resultsHash = new();
    private JsonSerializerOptions? _hashOptions;

    private static LedgerRecord Posting(LedgerEntry item) =>
        new(item.Tick, new(item.DebitAccount), new(item.CreditAccount), item.AmountMinor, item.Reason);

    // Между восстановлениями журнал только пополняется. Скобки и разделители
    // совпадают с компактной записью массива в SimulationJson.
    [JsonConverter(typeof(PrefixWriter))]
    private sealed class ArrayPrefix
    {
        public readonly MemoryStream Bytes = new();
        public int Count { get; private set; }
        public void Reset() { Count = 0; Bytes.SetLength(0); }
        public void Append(byte[] item)
        {
            if (Count > 0) Bytes.Position = Bytes.Length - 1;
            Bytes.WriteByte(Count == 0 ? (byte)'[' : (byte)',');
            Bytes.Write(item);
            Bytes.WriteByte((byte)']');
            Count++;
        }
        public object Journal(IReadOnlyList<LedgerEntry> ledger)
        {
            while (Count < ledger.Count && Bytes.Length < CacheLimit)
                Append(JsonSerializer.SerializeToUtf8Bytes(Posting(ledger[Count]), SimulationJson.Options));
            return Count == ledger.Count ? this : ledger.Select(Posting).ToArray();
        }
    }

    private sealed class PrefixWriter : JsonConverter<ArrayPrefix>
    {
        public override ArrayPrefix Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, ArrayPrefix array, JsonSerializerOptions options)
            => writer.WriteRawValue(array.Count == 0 ? "[]"u8 :
                array.Bytes.GetBuffer().AsSpan(0, checked((int)array.Bytes.Length)), true);
    }

    // Идентификатор добавляется один раз. Порядок поступления не влияет на порядок байтов.
    private sealed class OrderedRows<T>
    {
        private readonly SortedDictionary<string, byte[]> _rows = new(StringComparer.Ordinal);
        private readonly ArrayPrefix _array = new();
        public void Reset() { _rows.Clear(); _array.Reset(); }
        public object Snapshot(Dictionary<string,T> source)
        {
            if (source.Count == _array.Count) return _array;
            if (_array.Bytes.Length >= CacheLimit) return source.OrderBy(x => x.Key, StringComparer.Ordinal).ToArray();
            foreach (var row in source)
                if (!_rows.ContainsKey(row.Key))
                    _rows.Add(row.Key, JsonSerializer.SerializeToUtf8Bytes(row, SimulationJson.Options));
            _array.Reset();
            foreach (var bytes in _rows.Values) _array.Append(bytes);
            return _array;
        }
    }

    // У мирового снимка каждый раз новые массивы. Сравниваем все значения,
    // в том числе изменения старого заказа при неизменной длине.
    private static JsonSerializerOptions HashOptions()
    {
        var options = new JsonSerializerOptions(SimulationJson.Options);
        options.Converters.Add(new LastValue<CapitalOfferView[]>((a,b) => a.AsSpan().SequenceEqual(b), a => [..a]));
        options.Converters.Add(new LastValue<CapitalDemandView>((a,b) =>
            a.RandomState == b.RandomState && a.CommonPhase == b.CommonPhase &&
            a.Cycles.AsSpan().SequenceEqual(b.Cycles.AsSpan()) && a.Baseline.AsSpan().SequenceEqual(b.Baseline.AsSpan()) &&
            a.Periods.AsSpan().SequenceEqual(b.Periods.AsSpan()) && a.Orders.AsSpan().SequenceEqual(b.Orders.AsSpan()), a => a));
        return options;
    }

    private sealed class LastValue<T>(Func<T,T,bool> equal, Func<T,T> copy) : JsonConverter<T> where T : class
    {
        private T? _previous;
        private byte[]? _bytes;
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            if (_previous is not null && equal(_previous, value)) { writer.WriteRawValue(_bytes!, true); return; }
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, SimulationJson.Options);
            if (bytes.Length <= CacheLimit) { _previous = copy(value); _bytes = bytes; }
            writer.WriteRawValue(bytes, true);
        }
    }
}
