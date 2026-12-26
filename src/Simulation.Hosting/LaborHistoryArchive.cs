using Simulation.Core;
namespace Simulation.Hosting;

internal sealed record LaborHistoryArchive(EmploymentView[][] Groups,int[] References)
{
    private sealed class GroupComparer : IEqualityComparer<EmploymentView[]>
    {
        public bool Equals(EmploymentView[]? left,EmploymentView[]? right) =>
            left==right || left!=null && right!=null && left.AsSpan().SequenceEqual(right);
        public int GetHashCode(EmploymentView[] rows)
        {
            var code=new HashCode();
            foreach(var row in rows) code.Add(row);
            return code.ToHashCode();
        }
    }

    internal static LaborHistoryArchive Create(IEnumerable<LaborSample> samples)
    {
        var groups=new List<EmploymentView[]>();var ids=new List<int>();var index=new Dictionary<EmploymentView[],int>(new GroupComparer());
        foreach(var sample in samples)
        {
            var key=sample.EmploymentGroups;
            if(!index.TryGetValue(key,out int id)){id=groups.Count;groups.Add(sample.EmploymentGroups);index.Add(key,id);}ids.Add(id);
        }
        return new(groups.ToArray(),ids.ToArray());
    }
    internal LaborSample[] Restore(TickSample[] ticks)
    {
        if(Groups is null||References is null||References.Length!=ticks.Length||Groups.Any(g=>g is null)||References.Any(i=>i<0||i>=Groups.Length)||References.Distinct().Count()!=Groups.Length)throw new CheckpointException("InvalidLaborHistoryArchive");
        return References.Select((id,i)=>new LaborSample(ticks[i].Tick,Groups[id])).ToArray();
    }
}
