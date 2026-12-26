using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Simulation.Core;

namespace Simulation.Hosting;

// Полный снимок остаётся в графе. Рабочий кэш содержит только предыдущие
// неизменяемые поля этой проекции этого владельца. Сравнение по значению,
// в том числе в середине массива, где мог измениться старый счёт или заказ.
internal sealed class ObservationRecord
{
    private static readonly JsonSerializerOptions Metadata = new(SimulationJson.Options)
        { TypeInfoResolver=new DefaultJsonTypeInfoResolver() };
    private readonly Member[] _members;
    private int _shape=-1;
    private long _mask=-1;

    internal ObservationRecord(Type type)
    {
        Metadata.MakeReadOnly();
        _members=Metadata.GetTypeInfo(type).Properties.Where(p=>p.Get!=null).Select(p=>
        {
            var t=p.PropertyType;
            return t.IsGenericType && t.GetGenericTypeDefinition()==typeof(ImmutableArray<>)
                ? (Member)Activator.CreateInstance(typeof(Rows<>).MakeGenericType(t.GenericTypeArguments),p)!
                : new Member(p);
        }).ToArray();
        if (_members.Length>63) throw new InvalidOperationException("Too many observation fields");
    }

    private class Member(JsonPropertyInfo property)
    {
        private object? _value;
        private int _node=-1;
        public string Name => property.Name;

        public int Read(ObservationGraph graph,object source)
        {
            var value=property.Get!(source);
            if (property.ShouldSerialize?.Invoke(source,value)==false) return -1;
            if (_node<0 || !Equals(_value,value))
            {
                _node=Write(graph,value);
                _value=value;
            }
            return _node;
        }

        protected virtual int Write(ObservationGraph graph,object? value) =>
            graph.AddJson(JsonSerializer.SerializeToUtf8Bytes(value,property.PropertyType,SimulationJson.Options));
    }

    private sealed class Rows<T>(JsonPropertyInfo property) : Member(property)
    {
        private ImmutableArray<T> _previous;
        private int[] _ids=[];
        private int _root=-1;
        protected override int Write(ObservationGraph graph,object? value)
        {
            var rows=(ImmutableArray<T>)value!;
            if (rows.IsDefault) return base.Write(graph,value);
            if (_root>=0 && rows.AsSpan().SequenceEqual(_previous.AsSpan())) return _root;
            var ids=new int[rows.Length];
            for(int i=0;i<rows.Length;i++)
                ids[i]=i<_ids.Length && EqualityComparer<T>.Default.Equals(_previous[i],rows[i]) ? _ids[i] :
                    graph.AddJson(JsonSerializer.SerializeToUtf8Bytes(rows[i],SimulationJson.Options));
            _previous=rows;
            _ids=ids;
            return _root=graph.AddArray(ids);
        }
    }

    internal int Add(ObservationGraph graph,object source)
    {
        Span<int> children=stackalloc int[_members.Length];
        int used=0;
        long mask=0;
        for(int i=0;i<_members.Length;i++)
        {
            int id=_members[i].Read(graph,source);
            if (id<0) continue;
            mask|=1L<<i;
            children[used++]=id;
        }
        if (_mask!=mask)
        {
            _shape=graph.Shape(_members.Where((_,i)=>(mask & (1L<<i))!=0).Select(m=>m.Name).ToArray());
            _mask=mask;
        }
        return graph.AddRecord(_shape,children[..used].ToArray());
    }
}
