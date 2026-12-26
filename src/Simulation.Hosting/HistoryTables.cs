using System.Buffers;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Simulation.Core;

namespace Simulation.Hosting;

public static partial class CheckpointStore
{
    // В схеме сессии 5 рабочий снимок и таблицы архива имеют разные границы.
    // Манифест, контрольные суммы страниц, резервная копия и лимиты конверта 4 прежние.
    internal sealed record HistoryBlock(int Rows,int Plain,string Hash,byte[] Bytes);
    internal sealed record HistoryTables(HistoryBlock[] Nodes,HistoryBlock[] Turns,HistoryBlock[] Events,
        HistoryBlock[] Ledger,HistoryBlock[] Employment,HistoryBlock[] Groups);
    private const int BlockLimit=8*PageBytes;
    private const long ArchiveLimit=3L*MaxPlain;
    private static readonly ConditionalWeakTable<GameSession,Dictionary<string,byte[]>> PreviousHistory=new();

    private sealed class HistoryWriter(Dictionary<string,byte[]> previous)
    {
        internal readonly Dictionary<string,byte[]> Cache=[];
        private readonly ArrayBufferWriter<byte> _raw=new();
        private long _total;
        public HistoryBlock[] Pack<T>(T[] data,int batch)
        {
            var blocks=new List<HistoryBlock>();
            long bytes=0;
            for (int i=0;i<data.Length;)
            {
                int count=Math.Min(batch,data.Length-i);
                while (true)
                {
                    _raw.ResetWrittenCount();
                    using var writer=new Utf8JsonWriter(_raw);
                    JsonSerializer.Serialize(writer,new ReadOnlyMemory<T>(data,i,count),Structured);
                    writer.Flush();
                    if (_raw.WrittenCount<=BlockLimit) break;
                    if (count==1) throw TooLarge(_raw.WrittenCount,BlockLimit);
                    count/=2;
                }
                var span=_raw.WrittenSpan;
                bytes+=span.Length;
                _total+=span.Length;
                if (bytes>MaxPlain) throw TooLarge(bytes,MaxPlain);
                if (_total>ArchiveLimit) throw TooLarge(_total,ArchiveLimit);
                var hash=Fingerprint(span);
                if(!previous.TryGetValue(hash,out var encoded))
                {
                    var buffer=ArrayPool<byte>.Shared.Rent(BrotliEncoder.GetMaxCompressedLength(span.Length));
                    try
                    {
                        if(!BrotliEncoder.TryCompress(span,buffer,out int written,quality:5,window:22))
                            throw new CheckpointException("HistoryCompressionFailed");
                        encoded=buffer.AsSpan(0,written).ToArray();
                    }
                    finally { ArrayPool<byte>.Shared.Return(buffer,true); }
                }
                Cache[hash]=encoded;
                blocks.Add(new(count,span.Length,hash,encoded));
                i+=count;
            }
            return [..blocks];
        }
    }

    private static CheckpointException BadHistory()=>new("InvalidHistoryTable");

    private sealed class HistoryReader
    {
        private long _total;
        internal T[] Read<T>(HistoryBlock[] blocks,int maximum) where T:class
        {
            if (blocks is null || blocks.Length>16384) throw BadHistory();
            long count=0,bytes=0;
            foreach (var b in blocks)
            {
                if (b is null || b.Rows is <1 or >32768 || b.Plain is <2 or >BlockLimit ||
                    b.Hash is not {Length:64} || b.Bytes is not {Length:>0} || b.Bytes.Length>BrotliEncoder.GetMaxCompressedLength(b.Plain) ||
                    b.Rows>b.Plain || (count+=b.Rows)>maximum || (bytes+=b.Plain)>MaxPlain || (_total+=b.Plain)>ArchiveLimit)
                    throw BadHistory();
            }
            var output=new T[count];
            int i=0;
            foreach(var b in blocks)
            {
                var buffer=ArrayPool<byte>.Shared.Rent(b.Plain);
                try
                {
                    var raw=buffer.AsSpan(0,b.Plain);
                    using var decoder=new BrotliDecoder();
                    if(decoder.Decompress(b.Bytes,raw,out int read,out int written)!=OperationStatus.Done ||
                        read!=b.Bytes.Length || written!=b.Plain || Fingerprint(raw)!=b.Hash) throw BadHistory();
                    var rows=JsonSerializer.Deserialize<T[]>(raw,Structured);
                    if (rows is null || rows.Length!=b.Rows || rows.Any(row=>row is null)) throw BadHistory();
                    rows.CopyTo(output,i);
                    i+=rows.Length;
                }
                finally { ArrayPool<byte>.Shared.Return(buffer,true); }
            }
            return output;
        }
    }

    // Группа в истории меняется главным образом временем оценки и кредитом
    // мобильности. Все остальные поля входят в ключ, порядок строк сохраняется.
    private sealed record LaborRows(int[] Ids,long[] Ticks,long[] Credit);
    internal static SavedSession PackHistory(GameSession session,SavedSession s)
    {
        var w=s.World!;
        var controllers=s.Controllers!;
        var graph=controllers.ObservationArchive!;
        var labor=s.LaborArchive!;
        var writer=new HistoryWriter(PreviousHistory.GetOrCreateValue(session));
        var index=new Dictionary<EmploymentView,int>();
        var groups=new LaborRows[labor.Groups.Length];
        for(int i=0;i<groups.Length;i++)
        {
            var rows=labor.Groups[i];
            var group=new LaborRows(new int[rows.Length],new long[rows.Length],new long[rows.Length]);
            for(int j=0;j<rows.Length;j++)
            {
                var row=rows[j];
                var key=row with {AssessedAtTick=0,MobilityCredit=0};
                if(!index.TryGetValue(key,out int id)) index.Add(key,id=index.Count);
                group.Ids[j]=id;
                group.Ticks[j]=row.AssessedAtTick;
                group.Credit[j]=row.MobilityCredit;
            }
            groups[i]=group;
        }
        var tables=new HistoryTables(writer.Pack(graph.Nodes!,32768),writer.Pack(graph.Turns,1024),
            writer.Pack(w.Events,32768),writer.Pack(w.Ledger,16384),
            writer.Pack(index.OrderBy(p=>p.Value).Select(p=>p.Key).ToArray(),4096),writer.Pack(groups,256));
        PreviousHistory.AddOrUpdate(session,writer.Cache);
        return s with
        {
            SchemaVersion=5,History=tables,
            World=w with {Events=[],Ledger=[]},
            Controllers=controllers with { ObservationArchive=graph with { Nodes=[],Turns=[] } },
            LaborArchive=labor with { Groups=[] }
        };
    }

    internal static SavedSession ExpandHistory(SavedSession s)
    {
        if (s is not { SchemaVersion:5,History:{} parts,World:{Events.Length:0,Ledger.Length:0} w,
            Controllers.ObservationArchive:{Version:2,Nodes.Length:0,Turns.Length:0} graph,
            LaborArchive:{Groups.Length:0} labor,LaborSamples.Length:0 } ||
            s.Samples.Length!=labor.References.Length) throw BadHistory();

        var reader=new HistoryReader();
        var catalog=reader.Read<EmploymentView>(parts.Employment,2_000_000);
        var packed=reader.Read<LaborRows>(parts.Groups,s.Samples.Length);
        var groups=new EmploymentView[packed.Length][];
        long rows=0;
        for(int i=0;i<packed.Length;i++)
        {
            var group=packed[i];
            if (group.Ids==null || group.Ticks?.Length!=group.Ids.Length || group.Credit?.Length!=group.Ids.Length ||
                (rows+=group.Ids.Length)>12_000_000) throw BadHistory();
            var restored=groups[i]=new EmploymentView[group.Ids.Length];
            for(int j=0;j<restored.Length;j++)
            {
                int id=group.Ids[j];
                if((uint)id>=catalog.Length) throw BadHistory();
                restored[j]=catalog[id] with { AssessedAtTick=group.Ticks[j],MobilityCredit=group.Credit[j] };
            }
        }
        // Возвращаем ровно те структуры, которые проверяет обычный загрузчик:
        // граф, денежный журнал, события, контракты и состояние мира.
        return s with
        {
            SchemaVersion=4,History=null,
            World=w with { Events=reader.Read<SimulationEvent>(parts.Events,8_000_000),
                Ledger=reader.Read<LedgerRecord>(parts.Ledger,6_000_000) },
            Controllers=s.Controllers with { ObservationArchive=graph with {
                Nodes=reader.Read<ObservationNode>(parts.Nodes,8_000_000),
                Turns=reader.Read<ArchivedControllerTurn>(parts.Turns,2_000_000) } },
            LaborArchive=labor with { Groups=groups }
        };
    }
}
