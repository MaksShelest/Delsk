"""Разбор C и P. Только копия исходной ревизии без изменений рабочего каталога."""
from pathlib import Path
import subprocess
import sys
import tarfile
import json

base = json.loads((Path(__file__).parents[1]/'data/design.json').read_text())['base']


def build(root):
    root.mkdir(exist_ok=False, parents=True)
    inputs = ['Directory.Build.props','Directory.Build.targets','global.json','config/vnext/economy-catalog.json']
    inputs += ['src/'+p for p in ('Agents.Algorithmic','Simulation.Core','Simulation.Hosting','Agents.Llm','Research.Runner')]
    with subprocess.Popen(['git','archive',base,*inputs],stdout=subprocess.PIPE) as proc:
        with tarfile.open(fileobj=proc.stdout,mode='r|') as archive:
            archive.extractall(root,filter='data')
        assert proc.wait()==0
    v = root/'src/Agents.Algorithmic/EntrepreneurV2'
    (v/'Factor.cs').write_text('''namespace Agents.Algorithmic;
internal static class Factor
{
    internal static readonly string Key=System.Environment.GetEnvironmentVariable("E6311_FACTOR")!;
    internal static bool Accounts => Key is "1" or "5";
    internal static bool Rank => Key=="2";
    internal static bool Recipe => Key is "3" or "5";
    internal static bool Estimates => Key=="5";
}
''')

    def replace(name, old, new, n=1):
        file=v/(name+'.cs')
        src=file.read_text()
        assert src.count(old)==n,old
        file.write_text(src.replace(old,new))

    replace('Business','if (Memory.Economy!=null)', 'if (Factor.Estimates)')
    replace('Strategy','if (m.Economy is {} ledger)', 'if (Factor.Accounts && m.Economy is {} ledger)')
    replace('Strategy','m.Economy==null ?', '!Factor.Estimates || m.Economy==null ?')
    replace('Strategy','m.Economy!=null && l.Paid','Factor.Estimates && m.Economy!=null && l.Paid')
    replace('Recipes','b.Memory.Economy!=null','Factor.Recipe')
    replace('Recipes','b.Memory.Economy==null','!Factor.Recipe')
    replace('Assets','if (b.Memory.Economy!=null)\n        {\n            //','if (Factor.Rank)\n        {\n            //')
    # B4 использует Stats для исполнения P. Учёт и свидетельства покупок остаются исходными.
    replace('BusinessMemory','if (Economy!=null)', 'if (Factor.Accounts)',3)
    replace('BusinessMemory','Economy?.Observe(o,this);','if (Factor.Accounts) Economy?.Observe(o,this); else Economy?.Stats.Observe(o);')
    replace('Assets','if (b.Memory.Economy!=null)', 'if (Factor.Accounts)')
    replace('EntrepreneurController','(s.Memory.Economy!=null)', 'Factor.Accounts',2)
    replace('Options','        Study(b,ref ranked);','''        Study(b,ref ranked);
        if (ranked.Length>0)
        {
            var top=ranked[0];
            var cap=choices.Where(x=>x.Plan.Project!=null).MaxBy(x=>x.Score);
            Console.WriteLine($"rank,{b.Tick},{b.Actor},{top.Plan.Goal},{top.Score},{cap?.Plan.Goal},{cap?.Score},{cap?.Plan.Project?.Model},{b.Memory.Review}");
        }''')
    subprocess.run(['dotnet','build','src/Research.Runner','-c','Release','-p:RestoreLockedMode=true','-m:1'],
                   cwd=root,check=True)


if __name__=='__main__':
    build(Path(sys.argv[1]).resolve()/'isolate')
