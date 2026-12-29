using System.Collections;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
namespace Simulation.Hosting;

// Lossless JSON DAG. Arrays form persistent trees of at most32 children: appending
// a price/order does not copy every older prefix into every historical observation.
internal sealed record ObservationNode(int Kind,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? Json=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] int Shape=0,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] int[]? Children=null);
internal sealed class ObservationGraph
{
    internal readonly List<ObservationNode> Nodes=[];
    internal readonly List<string[]> Shapes=[];
    private readonly List<int> _depths=[];
    private readonly Dictionary<string,int> _atoms=new(StringComparer.Ordinal),_shapes=new(StringComparer.Ordinal);
    // Массив потомков принадлежит графу. Не удерживаем вторую копию в виде строки номеров.
    private readonly record struct BranchKey(int Kind, int Shape, int[] Children)
    {
        public bool Equals(BranchKey other) => Kind == other.Kind && Shape == other.Shape &&
            Children.AsSpan().SequenceEqual(other.Children);
        public override int GetHashCode()
        {
            var code = new HashCode();
            code.Add(Kind);
            code.Add(Shape);
            code.AddBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(Children.AsSpan()));
            return code.ToHashCode();
        }
    }
    private readonly Dictionary<BranchKey,int> _branches=[];
    private HashSet<(int,Type)> _validated=[];
    private readonly JsonSerializerOptions _metadata=new(Simulation.Core.SimulationJson.Options){TypeInfoResolver=new DefaultJsonTypeInfoResolver()};
    private readonly Dictionary<(Type,int),Type[]> _shapeTypes = [];
    internal ObservationGraph() => _metadata.MakeReadOnly();
    internal long ScalarCharacters {get;private set;}
    internal int AddJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Add(document.RootElement);
    }
    internal int AddJson(ReadOnlyMemory<byte> json)
    {
        using var document = JsonDocument.Parse(json);
        return Add(document.RootElement);
    }

    // В сериях DTO обычно повторяется одна форма. Сверяем каждое имя
    // в исходном порядке, в том числе экранированные ключи словарей.
    private readonly Dictionary<int, int> _lastShape = [];
    private int Shape(JsonElement value, int count)
    {
        if (_lastShape.TryGetValue(count, out int shape))
        {
            var known = Shapes[shape];
            int pos = 0;
            foreach (var field in value.EnumerateObject())
            {
                if (!field.NameEquals(known[pos])) break;
                pos++;
            }
            if (pos == count) return shape;
        }
        var names = new string[count];
        int i = 0;
        foreach (var field in value.EnumerateObject()) names[i++] = field.Name;
        return _lastShape[count] = Shape(names);
    }
    internal int Shape(string[] names)
    {
        string key = JsonSerializer.Serialize(names);
        if (!_shapes.TryGetValue(key, out int shape))
        {
            shape = Shapes.Count;
            Shapes.Add(names);
            _shapes.Add(key, shape);
        }
        return shape;
    }
    internal int AddRecord(int shape, int[] ids) => Branch(1,shape,ids);

    private int Add(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            var ids = new int[value.GetArrayLength()];
            int i = 0;
            foreach (var item in value.EnumerateArray()) ids[i++] = Add(item);
            return AddArray(ids);
        }
        if (value.ValueKind == JsonValueKind.Object)
        {
            var ids = new int[value.GetPropertyCount()];
            int shape = Shape(value, ids.Length);
            int i = 0;
            foreach (var field in value.EnumerateObject()) ids[i++] = Add(field.Value);
            return Branch(1, shape, ids);
        }
        string atom=value.GetRawText();
        if(_atoms.TryGetValue(atom,out int known))return known;
        int id=Nodes.Count;Nodes.Add(new(0,atom));_depths.Add(0);_atoms.Add(atom,id);ScalarCharacters+=atom.Length;return id;
    }
    internal int AddArray(int[] ids)
    {
        int kind = 2;
        while (ids.Length > 32)
        {
            var parts = new int[(ids.Length + 31) / 32];
            for (int i = 0; i < parts.Length; i++)
                parts[i] = Branch(kind, 0, ids[(32 * i)..Math.Min(ids.Length, 32 * (i + 1))]);
            ids = parts;
            kind = 3;
        }
        return Branch(kind, 0, ids);
    }
    private int Depth(int[] children)
    {
        int depth = 1;
        foreach (int child in children) depth = Math.Max(depth, _depths[child] + 1);
        if (depth > 128) throw new Simulation.Core.CheckpointException("ObservationGraphDepth");
        return depth;
    }
    private int Branch(int kind,int shape,int[] children)
    {
        var key=new BranchKey(kind,shape,children);
        if(_branches.TryGetValue(key,out int id))return id;
        int depth = Depth(children);
        id=Nodes.Count;Nodes.Add(new(kind,null,shape,children));_depths.Add(depth);_branches.Add(key,id);return id;
    }
    internal static ObservationGraph Restore(ObservationNode[] nodes,string[][] shapes)
    {
        if(nodes.Length>8_000_000||shapes.Length>100_000)throw new Simulation.Core.CheckpointException("ObservationGraphTooLarge");
        var graph=new ObservationGraph();
        graph.Nodes.EnsureCapacity(nodes.Length);
        graph._depths.EnsureCapacity(nodes.Length);
        foreach(var names in shapes)
        {
            if(names is null||names.Distinct(StringComparer.Ordinal).Count()!=names.Length||names.Any(n=>n is null))throw new Simulation.Core.CheckpointException("InvalidObservationShape");
            string key=JsonSerializer.Serialize(names);
            if(!graph._shapes.TryAdd(key,graph.Shapes.Count))throw new Simulation.Core.CheckpointException("DuplicateObservationShape");
            graph.Shapes.Add(names);
        }
        foreach(var node in nodes)
        {
            if(node is null||node.Kind is <0 or >3)throw new Simulation.Core.CheckpointException("InvalidObservationNode");
            if(node.Kind==0)
            {
                if(node.Json is null||node.Children is not null||node.Shape!=0)throw new Simulation.Core.CheckpointException("InvalidObservationAtom");
                using var json=JsonDocument.Parse(node.Json);
                if(json.RootElement.ValueKind is JsonValueKind.Array or JsonValueKind.Object||!graph._atoms.TryAdd(node.Json,graph.Nodes.Count))throw new Simulation.Core.CheckpointException("InvalidObservationAtom");
                graph.ScalarCharacters+=node.Json.Length;
            }
            else
            {
                if(node.Json is not null||node.Children is null||node.Children.Any(id=>id<0||id>=graph.Nodes.Count)||node.Kind!=1&&node.Children.Length>32||
                    node.Kind==1&&(node.Shape<0||node.Shape>=shapes.Length||node.Children.Length!=shapes[node.Shape].Length)||node.Kind!=1&&node.Shape!=0||
                    node.Kind==3&&node.Children.Any(id=>graph.Nodes[id].Kind is not(2 or 3)))throw new Simulation.Core.CheckpointException("InvalidObservationBranch");
                var key=new BranchKey(node.Kind,node.Shape,node.Children);
                if(!graph._branches.TryAdd(key,graph.Nodes.Count))throw new Simulation.Core.CheckpointException("DuplicateObservationBranch");
            }
            int depth = node.Kind == 0 ? 0 : graph.Depth(node.Children!);
            graph.Nodes.Add(node);graph._depths.Add(depth);
        }
        return graph;
    }
    internal void Validate(int id,Type type,int depth=0)
    {
        if(id<0||id>=Nodes.Count||depth>128)throw new Simulation.Core.CheckpointException("InvalidObservationReference");
        if(!_validated.Add((id,type)))return;
        var node=Nodes[id];
        if(node.Kind==0){_ = JsonSerializer.Deserialize(node.Json!,type,Simulation.Core.SimulationJson.Options);return;}
        type=Nullable.GetUnderlyingType(type)??type;var metadata=_metadata.GetTypeInfo(type);
        if(node.Kind is 2 or 3)
        {
            if(metadata.Kind!=JsonTypeInfoKind.Enumerable)throw new Simulation.Core.CheckpointException("ObservationCollectionTypeMismatch");
            if(node.Kind==3){foreach(int child in node.Children!)Validate(child,type,depth+1);return;}
            var element=type.IsArray?type.GetElementType()!:type.GetInterfaces().Prepend(type).First(t=>t.IsGenericType&&t.GetGenericTypeDefinition()==typeof(IEnumerable<>)).GetGenericArguments()[0];
            foreach(int child in node.Children!)Validate(child,element,depth+1);return;
        }
        if(metadata.Kind==JsonTypeInfoKind.Dictionary)
        {
            var dictionary=type.GetInterfaces().Prepend(type).First(t=>t.IsGenericType&&(t.GetGenericTypeDefinition()==typeof(IDictionary<,>)||t.GetGenericTypeDefinition()==typeof(IReadOnlyDictionary<,>)));
            var args=dictionary.GetGenericArguments();
            foreach(int child in node.Children!)Validate(child,args[1],depth+1);return;
        }
        if(metadata.Kind!=JsonTypeInfoKind.Object)throw new Simulation.Core.CheckpointException("ObservationObjectTypeMismatch");
        // Для данной пары типа и формы имена и обязательные поля неизменны.
        if (!_shapeTypes.TryGetValue((type, node.Shape), out var types))
        {
            var properties = metadata.Properties.ToDictionary(p => p.Name, StringComparer.Ordinal);
            var names = Shapes[node.Shape];
            types = new Type[names.Length];
            for (int n = 0; n < names.Length; n++)
            {
                if (!properties.TryGetValue(names[n], out var property)) throw new Simulation.Core.CheckpointException("UnknownObservationProperty");
                types[n] = property.PropertyType;
            }
            if (metadata.Properties.Any(p => p.IsRequired && !names.Contains(p.Name))) throw new Simulation.Core.CheckpointException("MissingObservationProperty");
            _shapeTypes.Add((type, node.Shape), types);
        }
        for (int n = 0; n < types.Length; n++) Validate(node.Children![n], types[n], depth + 1);
    }
    internal void CheckReachability(IEnumerable<int> roots)
    {
        var used = new bool[Nodes.Count];
        int remaining = used.Length;
        var pending = new Stack<int>(roots);
        while(pending.TryPop(out int id))
        {
            if (id < 0 || id >= Nodes.Count) throw new Simulation.Core.CheckpointException("InvalidObservationReference");
            if (used[id]) continue;
            used[id] = true;
            remaining--;
            foreach (int child in Nodes[id].Children ?? []) pending.Push(child);
        }
        if(remaining != 0)throw new Simulation.Core.CheckpointException("UnusedObservationNode");
    }
    internal void FinishValidation(IEnumerable<int> roots)
    {
        CheckReachability(roots);
        // Пары узел–тип нужны только при проверке загруженного архива.
        // В живом мире граф пополняется через AddJson, узлы не меняются.
        _validated = [];
        _shapeTypes.Clear();
    }

    internal void Write(Utf8JsonWriter writer,int id)
    {
        var node=Nodes[id];
        if(node.Kind==0){writer.WriteRawValue(node.Json!,true);return;}
        if(node.Kind==1)
        {writer.WriteStartObject();for(int n=0;n<node.Children!.Length;n++){writer.WritePropertyName(Shapes[node.Shape][n]);Write(writer,node.Children[n]);}writer.WriteEndObject();return;}
        writer.WriteStartArray();Elements(writer,id);writer.WriteEndArray();
    }
    private void Elements(Utf8JsonWriter writer,int id)
    {var n=Nodes[id];foreach(int child in n.Children!)if(n.Kind==3)Elements(writer,child);else Write(writer,child);}
    internal byte[] Bytes(int id)
    {using var stream=new MemoryStream();using(var writer=new Utf8JsonWriter(stream)){Write(writer,id);}return stream.ToArray();}
}
