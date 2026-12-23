using System.Buffers;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Только представление для хеша данного мира. В checkpoint остаются исходные записи.
    public object HashCacheStatistics() => new
    {
        LedgerRows = _ledgerHash.Count, LedgerBytes = _ledgerHash.Length, LedgerBlocks = _ledgerHash.Blocks.Count,
        LedgerCapacity = _ledgerHash.Blocks.Sum(b => (long)b.Capacity), LedgerUncachedRows = _economy.Ledger.Count - _ledgerHash.Count,
        CommandBytes = _commandsHash.Length, ResultBytes = _resultsHash.Length, RequestBytes = _emptyRequests.Length,
        ScratchBytes = _hashWriter?.Capacity ?? 0
    };
    private bool _cacheHashes = true;
    internal SimulationEngine ConfigureHashCache(bool enabled)
    {
        if (!enabled)
        {
            _readingHash?.GetAwaiter().GetResult();
            _ledgerHash.Reset();
            _commandsHash.Reset();
            _resultsHash.Reset();
            _hashWriter = null;
            _emptyOrderSet = null;
        }
        _cacheHashes = enabled;
        return this;
    }

    // В редких точках целостности пишем тот же канон сразу в SHA-256.
    // Многомегабайтный массив JSON и копии отсортированных блоков между тиками не нужны.
    private static string StreamHash(object payload)
    {
        using var sha = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
        JsonSerializer.Serialize(stream, payload, SimulationJson.Options);
        stream.FlushFinalBlock();
        return Convert.ToHexStringLower(sha.Hash!);
    }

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
        public int Capacity => _buffer.Capacity;
        private readonly List<(int Start, ReadOnlyMemory<byte> Bytes, ArrayPrefix? Array)> _parts = [];

        public CanonicalHash()
        {
            _options.Converters.Add(new PrefixWriter(this));
            _options.Converters.Add(new OfferBlocks(this));
            // Только неизменяемые строки. Для открытых массивов запоминаем свою копию.
            _options.Converters.Add(new LastValue<PlotView[]>(this,
                (a, b) => a.AsSpan().SequenceEqual(b), a => a.ToArray()));
            _options.Converters.Add(new LastValue<SettlementView[]>(this,
                (a, b) => a.AsSpan().SequenceEqual(b), a => a.ToArray()));
            _options.Converters.Add(new LastValue<ImmutableArray<RoadCell>>(this,
                (a, b) => a.AsSpan().SequenceEqual(b.AsSpan()), a => a));
            _options.Converters.Add(new LastValue<ImmutableArray<ExperienceGrant>>(this,
                (a, b) => a.AsSpan().SequenceEqual(b.AsSpan()), a => a));
            _options.Converters.Add(new LastValue<CapitalDemandView>(this, (a,b) =>
                ReferenceEquals(a,b) || a.RandomState == b.RandomState && a.CommonPhase == b.CommonPhase &&
                a.Cycles.AsSpan().SequenceEqual(b.Cycles.AsSpan()) && a.Baseline.AsSpan().SequenceEqual(b.Baseline.AsSpan()) &&
                a.Periods.AsSpan().SequenceEqual(b.Periods.AsSpan()) && a.Orders.AsSpan().SequenceEqual(b.Orders.AsSpan()), a => a));
        }

        public void Part(Utf8JsonWriter writer, ReadOnlyMemory<byte> bytes, ArrayPrefix? array = null)
        {
            writer.WriteNullValue();
            _parts.Add((checked((int)writer.BytesCommitted + writer.BytesPending - 4), bytes, array));
        }

        public string Compute(object value, Action<string,int>? measured)
        {
            Prepare(value, measured);
            return Digest(measured);
        }

        public void Prepare(object value, Action<string,int>? measured)
        {
            _buffer.ResetWrittenCount();
            _parts.Clear();
            using (var writer = new Utf8JsonWriter(_buffer, new JsonWriterOptions { Encoder = _options.Encoder }))
                JsonSerializer.Serialize(writer, value, _options);
            measured?.Invoke("serialize", _buffer.WrittenCount + _parts.Sum(p => (p.Array?.Length ?? p.Bytes.Length) - 4));
        }

        public string Digest(Action<string,int>? measured)
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int next = 0;
            foreach (var part in _parts)
            {
                sha.AppendData(_buffer.WrittenSpan[next..part.Start]);
                if (part.Array is { } array) array.WriteTo(sha);
                else sha.AppendData(part.Bytes.Span);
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
                    if (_emptyOrderSet is null || _emptyOrderSet.Length > _orderedOffers.Length ||
                        !_orderedOffers.AsSpan(0,_emptyOrderSet.Length).SequenceEqual(_emptyOrderSet))
                        _emptyRequests.Reset();
                    for (int i = _emptyRequests.Count; i < _orderedOffers.Length; i++)
                    {
                        var order = _orderedOffers[i];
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
        private const int BlockBytes = 64 * 1024;
        public List<MemoryStream> Blocks { get; } = [];
        public int Count { get; private set; }
        public int Length { get; private set; } = 2;
        public void Reset() { Count = 0; Length = 2; Blocks.Clear(); }
        public void Append(byte[] item)
        {
            if (Blocks.Count == 0 || Blocks[^1].Length + item.Length + 1 > BlockBytes)
                Blocks.Add(new MemoryStream(Math.Max(BlockBytes,item.Length)));
            var block = Blocks[^1];
            if (block.Length != 0) block.WriteByte((byte)',');
            block.Write(item);
            Length += item.Length + (Count++ == 0 ? 0 : 1);
        }

        // Для сортируемых коллекций заменяем только изменённый блок.
        public void Replace(int index, IList<byte[]> items, bool insert)
        {
            if (insert)
            {
                if (Blocks.Count > 0) Length++;
                Blocks.Insert(index,new MemoryStream());
            }
            var block = Blocks[index];
            Length -= (int)block.Length;
            block.SetLength(0);
            foreach (var item in items)
            {
                if (block.Length != 0) block.WriteByte((byte)',');
                block.Write(item);
            }
            Length += (int)block.Length;
        }

        // Строки хранятся только в готовом блоке. При вставке сдвигаем суффикс,
        // при делении убираем запятую на границе (её запишет WriteTo).
        public void Insert(int index, int offset, ReadOnlySpan<byte> row)
        {
            if (Blocks.Count == 0) Blocks.Add(new MemoryStream());
            var block = Blocks[index];
            int old = (int)block.Length;
            int extra = row.Length + (old == 0 ? 0 : 1);
            block.SetLength(old + extra);
            var bytes = block.GetBuffer().AsSpan();
            bytes[offset..old].CopyTo(bytes[(offset + extra)..]);
            if (offset == old && old != 0) bytes[offset++] = (byte)',';
            row.CopyTo(bytes[offset..]);
            if (offset < old) bytes[offset + row.Length] = (byte)',';
            Length += extra;
        }

        public void Split(int index, int offset)
        {
            var left = Blocks[index];
            var right = new MemoryStream((int)left.Length - offset);
            right.Write(left.GetBuffer(), offset, (int)left.Length - offset);
            left.SetLength(offset - 1);
            Blocks.Insert(index + 1, right);
        }

        public void WriteTo(IncrementalHash sha)
        {
            sha.AppendData("["u8);
            for (int i=0; i<Blocks.Count; i++)
            {
                if (i!=0) sha.AppendData(","u8);
                var block = Blocks[i];
                sha.AppendData(block.GetBuffer().AsSpan(0,(int)block.Length));
            }
            sha.AppendData("]"u8);
        }

        public object Journal(IReadOnlyList<LedgerEntry> ledger)
        {
            while (Count < ledger.Count)
                Append(JsonSerializer.SerializeToUtf8Bytes(Posting(ledger[Count]), SimulationJson.Options));
            return this;
        }
    }

    private sealed class PrefixWriter(CanonicalHash hash) : JsonConverter<ArrayPrefix>
    {
        public override ArrayPrefix Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, ArrayPrefix array, JsonSerializerOptions options)
            => hash.Part(writer, default, array);
    }

    // Ключи сортируются в ordinal-порядке, без зависимости от порядка исполнения.
    // Блоки делятся пополам. При добавлении не копируем весь старый JSON.
    private sealed class OrderedRows<T>
    {
        private readonly List<SortedList<string,int>> _blocks = [];
        private static int Offset(SortedList<string,int> block, int count)
        {
            int offset = 0;
            for (int i = 0; i < count; i++) offset += block.Values[i] + 1;
            return offset;
        }
        private readonly ArrayPrefix _array = new();
        private readonly List<string> _pending = [];
        private int _count;
        public int Length => _array.Length;
        public void Reset() { _count = 0; _blocks.Clear(); _pending.Clear(); _array.Reset(); }
        public void Added(string key) => _pending.Add(key);
        public object Snapshot(Dictionary<string,T> source)
        {
            if (_count + _pending.Count != source.Count)
            {
                // Сразу после восстановления все строки пришли из checkpoint.
                Reset();
                _pending.AddRange(source.Keys);
            }
            foreach (var key in _pending)
            {
                int lo = 0, hi = _blocks.Count - 1;
                while (lo < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (string.CompareOrdinal(_blocks[mid].Keys[^1], key) < 0) lo = mid + 1;
                    else hi = mid;
                }
                if (_blocks.Count == 0) _blocks.Add(new(StringComparer.Ordinal));
                var block = _blocks[lo];
                var row = new KeyValuePair<string,T>(key, source[key]);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(row, SimulationJson.Options);
                block.Add(key, bytes.Length);
                int pos = block.IndexOfKey(key);
                int offset = Offset(block, pos);
                if (pos > 0 && pos == block.Count - 1) offset--;
                _array.Insert(lo, offset, bytes);
                if (block.Count > 64)
                {
                    _array.Split(lo, Offset(block, 32));
                    var right = new SortedList<string,int>(StringComparer.Ordinal);
                    while (block.Count > 32)
                    {
                        right.Add(block.Keys[32],block.Values[32]);
                        block.RemoveAt(32);
                    }
                    _blocks.Insert(lo+1,right);
                }
                _count++;
            }
            _pending.Clear();
            return _array;
        }
    }

    // Проверяем все элементы, включая запоздалое изменение старой заявки.
    // Массив последнего среза принадлежит кэшу, наружу он не передаётся.
    private sealed class OfferBlocks(CanonicalHash hash) : JsonConverter<CapitalOfferView[]>
    {
        private CapitalOfferView[] _previous = [];
        private readonly ArrayPrefix _array = new();
        public override CapitalOfferView[] Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
            => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, CapitalOfferView[] value, JsonSerializerOptions options)
        {
            const int size = 128;
            if (value.Length < _previous.Length) { _array.Reset(); _previous = []; }
            int oldLength = _previous.Length;
            if (oldLength != value.Length) Array.Resize(ref _previous,value.Length);
            for (int i=0; i<value.Length; i+=size)
            {
                int n = Math.Min(size,value.Length-i);
                var rows = value.AsSpan(i,n);
                if (i+n <= oldLength && rows.SequenceEqual(_previous.AsSpan(i,n))) continue;
                var chunk = JsonSerializer.SerializeToUtf8Bytes(rows.ToArray(),SimulationJson.Options);
                _array.Replace(i/size,[chunk[1..^1]],i/size == _array.Blocks.Count);
                rows.CopyTo(_previous.AsSpan(i,n));
            }
            hash.Part(writer,default,_array);
        }
    }

    // У мирового снимка каждый раз новые массивы. Сравниваем все значения,
    // в том числе изменения старого заказа при неизменной длине.
    private sealed class LastValue<T>(CanonicalHash hash, Func<T,T,bool> equal, Func<T,T> copy) : JsonConverter<T>
    {
        private T? _previous;
        private byte[]? _bytes;
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            if (_bytes is not null && equal(_previous!, value)) { hash.Part(writer, _bytes!); return; }
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, SimulationJson.Options);
            _previous = copy(value); _bytes = bytes;
            hash.Part(writer, bytes);
        }
    }
}
