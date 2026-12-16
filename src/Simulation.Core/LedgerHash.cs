using System.Buffers;
using System.Security.Cryptography;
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
    private CanonicalHash? _hashWriter;

    // Порядок и байты канонического JSON неизменны. Сериализатор формирует каркас,
    // а для готовых фрагментов отмечает ровно четыре байта null. Хеш получает вместо
    // них исходные байты, без создания многомегабайтного массива на каждом тике.
    private sealed class CanonicalHash
    {
        private readonly JsonSerializerOptions _options = new(SimulationJson.Options);
        private readonly ArrayBufferWriter<byte> _buffer = new();
        private readonly List<(int Start, ReadOnlyMemory<byte> Bytes)> _parts = [];

        public CanonicalHash()
        {
            _options.Converters.Add(new PrefixWriter(this));
            _options.Converters.Add(new LastValue<CapitalOfferView[]>(this, (a,b) => a.AsSpan().SequenceEqual(b), a => [..a]));
            _options.Converters.Add(new LastValue<CapitalDemandView>(this, (a,b) =>
                ReferenceEquals(a,b) || a.RandomState == b.RandomState && a.CommonPhase == b.CommonPhase &&
                a.Cycles.AsSpan().SequenceEqual(b.Cycles.AsSpan()) && a.Baseline.AsSpan().SequenceEqual(b.Baseline.AsSpan()) &&
                a.Periods.AsSpan().SequenceEqual(b.Periods.AsSpan()) && a.Orders.AsSpan().SequenceEqual(b.Orders.AsSpan()), a => a));
        }

        public void Part(Utf8JsonWriter writer, ReadOnlyMemory<byte> bytes)
        {
            writer.WriteNullValue();
            _parts.Add((checked((int)writer.BytesCommitted + writer.BytesPending - 4), bytes));
        }

        public string Compute(object value, Action<string,int>? measured)
        {
            _buffer.ResetWrittenCount();
            _parts.Clear();
            using (var writer = new Utf8JsonWriter(_buffer, new JsonWriterOptions { Encoder = _options.Encoder }))
                JsonSerializer.Serialize(writer, value, _options);
            measured?.Invoke("serialize", _buffer.WrittenCount + _parts.Sum(p => p.Bytes.Length - 4));
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int next = 0;
            foreach (var part in _parts)
            {
                sha.AppendData(_buffer.WrittenSpan[next..part.Start]);
                sha.AppendData(part.Bytes.Span);
                next = part.Start + 4;
            }
            sha.AppendData(_buffer.WrittenSpan[next..]);
            string hash = Convert.ToHexStringLower(sha.GetHashAndReset());
            measured?.Invoke("sha256", 0);
            return hash;
        }
    }

    // Просроченный заказ больше не принимает заявки. Пустой индекс действителен
    // только для того же набора заказов и при отсутствии заявок в активном хвосте.
    private CapitalOffer[]? _emptyOrderSet;
    private readonly ArrayPrefix _emptyRequests = new();
    private object RequestSnapshot(bool cached)
    {
        if (cached)
        {
            var current = CurrentOrders();
            if (!current.Any(o => o.Requests.Count != 0))
            {
                if (!ReferenceEquals(_emptyOrderSet, _orderedOffers))
                {
                    _emptyRequests.Reset();
                    foreach (var order in _orderedOffers)
                    {
                        if (_emptyRequests.Bytes.Length >= CacheLimit) break;
                        _emptyRequests.Append(JsonSerializer.SerializeToUtf8Bytes(
                            new { Key = order.Definition.Id, Requests = Array.Empty<object>() }, SimulationJson.Options));
                    }
                    _emptyOrderSet = _orderedOffers;
                }
                if (_emptyRequests.Count == _orderedOffers.Length) return _emptyRequests;
            }
        }
        return _offers.OrderBy(x => x.Key).Select(x => new { x.Key, Requests = x.Value.Requests.OrderBy(r => r.Key).ToArray() }).ToArray();
    }

    private static LedgerRecord Posting(LedgerEntry item) =>
        new(item.Tick, new(item.DebitAccount), new(item.CreditAccount), item.AmountMinor, item.Reason);

    // Между восстановлениями журнал только пополняется. Скобки и разделители
    // совпадают с компактной записью массива в SimulationJson.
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

    private sealed class PrefixWriter(CanonicalHash hash) : JsonConverter<ArrayPrefix>
    {
        public override ArrayPrefix Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, ArrayPrefix array, JsonSerializerOptions options)
        {
            if (array.Count == 0) writer.WriteRawValue("[]"u8, true);
            else hash.Part(writer, array.Bytes.GetBuffer().AsMemory(0, checked((int)array.Bytes.Length)));
        }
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
    private sealed class LastValue<T>(CanonicalHash hash, Func<T,T,bool> equal, Func<T,T> copy) : JsonConverter<T> where T : class
    {
        private T? _previous;
        private byte[]? _bytes;
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            if (_previous is not null && equal(_previous, value)) { hash.Part(writer, _bytes!); return; }
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, SimulationJson.Options);
            if (bytes.Length <= CacheLimit) { _previous = copy(value); _bytes = bytes; }
            hash.Part(writer, bytes);
        }
    }
}
