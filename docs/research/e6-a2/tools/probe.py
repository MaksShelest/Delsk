"""Создаёт экспериментальную сборку только в новом пустом каталоге артефактов."""
import subprocess
import sys
import tarfile
from pathlib import Path
from worlds import BASE

# Единственное вмешательство при сортировке уже созданных вариантов.
HOOK = r'''
        if (ranked.Length>0)
        {
            var original=ranked[0];
            bool Capital(Choice x) => x.Plan.Details.Constraint is "PositiveReturn" or
                "ExpansionMaterials" or "WorkshopMaterials" or "ShopMaterials";
            Choice? First(IEnumerable<Choice> candidates) => candidates.OrderByDescending(c=>c.Score)
                .ThenBy(c=>c.Plan.Key,StringComparer.Ordinal).FirstOrDefault();
            var cap=First(choices.Where(Capital));
            Choice? flow=null;
            // Уехать сейчас или довезти сырьё и забрать заодно следующую партию.
            var p=original.Plan;
            if (p.Goal=="HaulOutput" && b.Bag.OccupiedVolume==0 &&
                b.Lines.FirstOrDefault(l=>l.Id==p.Details.Plant && l.Product==p.Details.Item) is {} l &&
                !l.Full && b.Cash>=b.Reserve+l.BatchCost && !b.Preparing(l))
            {
                long q=Business.Free(l.Output,l.Product)+l.Recipe.OutputQuantity;
                if (q<=b.Room(b.Bag,l.Product) && l.Buyers>=q &&
                    b.Room(l.Output,l.Product)>=l.Recipe.OutputQuantity)
                {
                    flow=First(choices.Where(x=>x.Plan.Details.Plant==l.Id &&
                        x.Plan.Details.Constraint=="MissingInput" &&
                        x.Plan.Goal is "Harvest" or "OwnSupply" or "CollectPaid" or "DeliverInput"));
                }
            }
            string mode=Environment.GetEnvironmentVariable("E6A2_MODE") ?? "";
            var chosen=(mode switch {"K"=>cap,"F"=>flow,"D"=>null,
                _=>throw new InvalidOperationException("E6A2 mode")}) ?? original;
            if (cap!=null || flow!=null)
                Console.WriteLine($"A2,{b.Tick},{b.Actor},{b.Memory.Strategy},{original.Plan.Goal},{original.Score},{cap?.Plan.Goal},{cap?.Score},{flow?.Plan.Goal},{flow?.Score},{chosen.Plan.Goal},{chosen!=original}");
            if (chosen!=original)
                ranked=[chosen,..ranked.Where(x=>x!=chosen).Take(3)];
        }
'''
def build(root):
    root=root.resolve()/'copy'
    root.mkdir(exist_ok=False,parents=True)
    inputs=['Directory.Build.props','Directory.Build.targets','global.json','config/vnext/economy-catalog.json']
    inputs += ['src/'+p for p in ('Agents.Algorithmic','Simulation.Core','Simulation.Hosting','Agents.Llm','Research.Runner')]
    with subprocess.Popen(['git','archive',BASE,*inputs],stdout=subprocess.PIPE) as proc:
        with tarfile.open(fileobj=proc.stdout,mode='r|') as archive:
            archive.extractall(root,filter='data')
        assert proc.wait()==0
    file=root/'src/Agents.Algorithmic/EntrepreneurV2/Options.cs'
    code=file.read_text()
    point='        var scores = ranked.Select'
    assert code.count(point)==1
    file.write_text(code.replace(point,HOOK+point))
    subprocess.run(['dotnet','build','src/Research.Runner','-c','Release','-p:RestoreLockedMode=true','-m:1'],
                   cwd=root,check=True)

if __name__=='__main__':
    build(Path(sys.argv[1]))
