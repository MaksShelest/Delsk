using System.IO.Compression;
using System.Text.Json;
using Simulation.Core;

namespace Simulation.Hosting;

internal sealed partial class ControllerObservationPool
{
    // Таблица ходов задаёт порядок JSONL. Индекс и страницы лежат в одном ZIP,
    // поэтому один ход можно прочесть независимо от размера развёрнутого файла.
    internal void WriteIndex(Stream output, bool compact = false)
    {
        const int nodePage = 2048, turnPage = 128;
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen:true);
        void Page<T>(string name, T value)
        {
            var entry = archive.CreateEntry(name,CompressionLevel.Fastest);
            entry.LastWriteTime = new DateTimeOffset(1980,1,1,0,0,0,TimeSpan.Zero);
            using var stream = entry.Open();
            JsonSerializer.Serialize(stream,value,SimulationJson.Options);
        }

        // Не экспортируем узлы измерителей из checkpoint, если их не видел контроллер.
        var used = new bool[_graph.Nodes.Count];
        foreach (var row in _turns)
            foreach (int id in row.Fields)
            {
                if (id < 0 || id >= used.Length) throw new CheckpointException("InvalidObservationReference");
                used[id] = true;
            }
        for (int i = used.Length-1; i >= 0; i--)
            if (used[i] && _graph.Nodes[i].Children is { } children)
                foreach (int child in children)
                {
                    if (child < 0 || child >= i) throw new CheckpointException("InvalidObservationReference");
                    used[child] = true;
                }

        // Сохраняем прежние номера для архивов в пределах лимита читателя.
        // При переполнении убираем только пропуски. Сам граф нужен для сохранения
        // с измерителями, поэтому номера и массивы потомков в нём не меняем.
        int count = used.Length;
        int[]? ids = null;
        if ((compact || used.Length > 8_000_000) && used.AsSpan().Contains(false))
        {
            ids = new int[used.Length];
            count = 0;
            for (int i = 0; i < used.Length; i++)
                ids[i] = used[i] ? count++ : -1;
        }
        int ExportId(int id)
        {
            if (ids is null) return id;
            return ids[id] >= 0 ? ids[id] : throw new CheckpointException("InvalidObservationReference");
        }
        Page("index.json",new
        {
            Version = 1, NodePage = nodePage, TurnPage = turnPage, Nodes = count,
            Newline = Environment.NewLine, Fields = ExportFields.Select(f=>f.JsonName),
            _graph.Shapes, Rows = _turns.Select(t=>new[]{t.Turn.Tick,t.Turn.Actor.Value})
        });
        if (ids is null)
        {
            for (int i=0; i<used.Length; i+=nodePage)
                Page($"nodes/{i/nodePage}",Enumerable.Range(i,Math.Min(nodePage,used.Length-i))
                    .Select(id=>used[id] ? _graph.Nodes[id] : null));
        }
        else
        {
            var page = new List<ObservationNode>(nodePage);
            int number = 0;
            for (int i = 0; i < used.Length; i++)
            {
                if (!used[i]) continue;
                var node = _graph.Nodes[i];
                if (ids[i] != i && node.Children is { } children)
                {
                    int[]? copy = null;
                    for (int j = 0; j < children.Length; j++)
                    {
                        int id = ExportId(children[j]);
                        if (id != children[j]) (copy ??= (int[])children.Clone())[j] = id;
                    }
                    if (copy is not null) node = node with { Children = copy };
                }
                page.Add(node);
                if (page.Count != nodePage) continue;
                Page($"nodes/{number++}", page);
                page.Clear();
            }
            if (page.Count != 0) Page($"nodes/{number}", page);
        }
        for (int i=0; i<_turns.Count; i+=turnPage)
            Page($"turns/{i/turnPage}",_turns.GetRange(i,Math.Min(turnPage,_turns.Count-i)).Select(row=>new
            {
                Metadata = JsonSerializer.Serialize(row.Turn,SimulationJson.Options),
                Roots = ExportFields.Select(field =>
                {
                    int id = row.Fields[field.Index];
                    return field.OmitNull && _graph.Nodes[id].Json == "null" ? -1 : ExportId(id);
                })
            }));
    }
}

public sealed partial class GameSession
{
    internal void WriteDecisionIndex(Stream output)
    {
        if (_observationPool is null) PoolControllerHistory();
        _observationPool!.WriteIndex(output);
    }
}
