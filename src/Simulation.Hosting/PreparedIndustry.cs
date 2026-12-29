using Simulation.Core;

namespace Simulation.Hosting;

// Отдельная начальная конфигурация исследования. На обычное открытие бизнеса не влияет.
internal static class PreparedIndustry
{
    internal static ScenarioDefinition Create(ScenarioDefinition scenario)
    {
        if(scenario.Economy?.Industry?.Supply==null || scenario.Participants.Length!=10 ||
            scenario.NewGame==null || scenario.Layout==null || scenario.CapitalDemand==null)
            throw new ArgumentException("Подготовленный город требует десять участников и 1.15 со снабжением");
        string[] directions=["dairy","materials","metallurgy","machinery","woodworking","chemical","food","electronics","food","dairy"];
        var terminal=scenario.CapitalDemand.Terminal;
        long Distance(Cell cell)=>Math.Abs(cell.X-terminal.X)+Math.Abs(cell.Z-terminal.Z);
        var sites=scenario.Layout.IndustrialLots.Where(l=>IndustrialParcels.TryFrame(l)!=null)
            .Select(l=>(Lot:l,Home:IndustrialParcels.TryFrame(l)!.Value.Anchor))
            .OrderBy(x=>Distance(x.Home)).ThenBy(x=>x.Lot.Id,StringComparer.Ordinal).Take(directions.Length).ToArray();
        if(sites.Length!=directions.Length)throw new ArgumentException("Недостаточно промышленных участков");
        var plots=scenario.Plots!.ToArray();
        var buildings=scenario.Buildings!.ToList();
        var nodes=scenario.ResourceNodes.ToArray();
        for(int i=0;i<sites.Length;i++)
        {
            long owner=scenario.Participants[i].Id;
            var (lot,home)=sites[i];
            for(int j=0;j<plots.Length;j++)
                if(lot.Cells.Contains(plots[j].Position))plots[j]=plots[j] with {OwnerId=owner};
            buildings.Add(new(101+i,owner,home,directions[i],Level:3));
            if(i<8)continue;
            string item=i==8?"grain":"milk";
            var site=nodes.Where(x=>x.ItemId==item && x.Rules is {Public:false,InitialOwner:null})
                .MinBy(x=>Distance(x.Position))??throw new ArgumentException("Нет участка для добычи "+item);
            nodes[Array.IndexOf(nodes,site)]=site with {Rules=site.Rules! with {InitialOwner=owner}};
        }
        return scenario with {Buildings=[..buildings],Plots=plots,ResourceNodes=nodes,
            NewGame=scenario.NewGame with {PreparedSupply=true}};
    }
}
