"""Подготовленная передача управления. Переиспользуем стенд E6.A и его штатный Core."""
from pathlib import Path
import subprocess
import json
import sys
import shutil

src=Path('tools/E6Reference').resolve()
sys.path.insert(0,str(src))
import check

def replaced(s,old,new):
    assert s.count(old)==1,old
    return s.replace(old,new)

def generate(root):
    root.mkdir(exist_ok=False,parents=True)
    for name in ['Natural.cs','Program.cs','packages.lock.json']:
        shutil.copy(src/name,root)
    project=(src/'E6Reference.csproj').read_text().replace('../../src/',str(Path('src').resolve())+'/')
    (root/'E6Reference.csproj').write_text(project)
    s=(src/'Supply.cs').read_text()
    s=replaced(s,'string id,AlgorithmicController medium','string id,IController medium')
    s=replaced(s,'public bool UsesEconomicPlanning => true;', '''public bool UsesEconomicPlanning => true;
    public bool UsesSaleFeedback => medium.UsesSaleFeedback;''')
    s=replaced(s,'new Reference(id,new AlgorithmicController(settings,','''new Reference(id,
            Environment.GetEnvironmentVariable("E6A2_V2")=="1"
            ? new EntrepreneurController(settings) : new AlgorithmicController(settings,''')
    # Вариант маршрута читает товар, транспорт и свободную клетку из проекции.
    s=replaced(s,'var truck = o.Fleet!.Vehicles.SingleOrDefault(v=>v.Model.Id=="sputnik20");','''var truck = o.Fleet!.Vehicles.FirstOrDefault(v=>v.Model.EquipmentTypeId==null && !v.Model.MaterialsOnly);
        var recipe=o.Map.Recipes.Single(r=>r.Id==e.RecipeId);''')
    s=replaced(s,'new(input.Id.Value,"wood",false)','new(input.Id.Value,recipe.Ingredients.Single().ItemId,false)')
    s=replaced(s,'new(machine!.StorageId.Value,"wood",true)','new(machine!.StorageId.Value,raw.Item,true)')
    s=replaced(s,'new(output.Id.Value,"plank",true,0,true)','new(output.Id.Value,recipe.OutputItem,true,0,true)')
    s=replaced(s,'shop.InputId.Value:0,"plank",false','shop.InputId.Value:0,recipe.OutputItem,false')
    s=replaced(s,'return new(ActionKind.MoveTo,Target:new(14,2));','''{
                var here=o.Participant.Position;
                var free=new[]{new Cell(here.X,here.Z+1),new Cell(here.X,here.Z-1),
                    new Cell(here.X+1,here.Z),new Cell(here.X-1,here.Z)}
                    .Where(c=>c.X>=0 && c.Z>=0 && c.X<o.Map.Width && c.Z<o.Map.Height &&
                        !o.Map.BlockedCells.Contains(c) && !o.Fleet.Vehicles.Any(v=>v.Position==c))
                    .OrderBy(c=>o.Roads?.Cells.Any(x=>x.Cell==c)==true);
                foreach(var c in free)return new(ActionKind.MoveTo,Target:c);
            }''')
    (root/'Supply.cs').write_text(s)
    subprocess.run(['dotnet','build',root,'-c','Release','-p:RestoreLockedMode=true','-m:1'],check=True)

def execute(root):
    import os
    result=[]
    for mode,cases in [('0',['R1w','R1d','R1m','R7','R7c','R8','R8a']),('1',['R8'])]:
        raw=root/(mode+'.jsonl')
        with raw.open('w') as stream:
            subprocess.run(['dotnet',root/'bin/Release/net10.0/E6Reference.dll',*cases],
                           env=dict(os.environ,E6A2_V2=mode),stdout=stream,check=True)
        rows=[json.loads(line) for line in raw.read_text().splitlines()]
        assert [x['id'] for x in rows]==cases
        for r in rows:
            if r['id'].startswith('R1'):
                check.verify_limit(r)
            else:
                if mode=='1':
                    r['id']='R8-V2'
                assert sum(r['cashBook'].values())==r['cash']-r['before']['moneyMinor']
                assert r['gross']==r['cashBook'].get('CapitalSettlement',0)
                assert r['output']==12*len(r['cycles']) and sum(r['reasons'].values())==700
            result.append(r)
    assert len({r['opening'] for r in result[3:]})==1
    print('Тики',sum(x['ticks'] for x in result))
    (root/'reference.jsonl').write_text(''.join(json.dumps(r,separators=(',',':'),ensure_ascii=False)+'\n' for r in result))

if __name__=='__main__':
    root=Path(sys.argv[1])/'bench'
    generate(root)
    execute(root)
