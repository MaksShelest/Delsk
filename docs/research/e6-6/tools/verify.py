"""Проверка итоговых таблиц без запуска симуляции и без зависимости от DLL."""
from pathlib import Path
from collections import Counter
import csv
import json
import sys

DOC = Path(__file__).resolve().parents[1]
DATA = DOC/'data'


def read(f):
    return json.loads(f.read_bytes())


def rows(name):
    with (DATA/(name+'.csv')).open(encoding='utf-8') as f:
        return list(csv.DictReader(f))


def budget(folder):
    debits = {}
    for p in sorted(folder.rglob('cost.json')):
        meta = read(p)
        key = p.parent.name
        assert key not in debits
        summary = read(p.parent/'run/summary.json')
        assert summary['status']=='succeeded'
        progress = read(p.parent/'run/run-progress.json')
        assert progress['tick']-progress['startTick']==meta['ticks']
        debits[key] = dict(ticks=meta['ticks'],start=progress['startTick'],end=progress['tick'],
            state=summary['stateHash'],binary=meta.get('dlls',{}).get('Research.Runner.dll'))
    total = sum(v['ticks'] for v in debits.values())
    (DATA/'budget.json').write_text(json.dumps(dict(total=total,runs=debits),indent=2)+'\n')


def check():
    design = read(DATA/'design.json')
    costs = read(DATA/'budget.json')
    runs = read(DATA/'runs.json')
    assert set(runs)|{'V41719-3000','resume-G41719'}==costs['runs'].keys()
    assert sum(x['ticks'] for x in costs['runs'].values())==costs['total']<=design['limit']
    assert all(x['end']<=design['perRunLimit'] for x in costs['runs'].values())
    previous = read(DOC.parent/'e6-5/data/final/runs.json')
    for key in ('D42','D41719'):
        assert previous[key]['state']==runs[key]['state']
        assert previous[key]['controller']==runs[key]['controller']
        assert all(previous[key]['hashes'][p]==s for p,s in runs[key]['hashes'].items())
    for a,b in [('D42','A42'),('D41719','A41719'),('F42','R42')]:
        for prop in ['state','controller','hashes','roster']:
            assert runs[a][prop]==runs[b][prop],(a,b,prop)
    for seed in design['seeds']:
        a,b = (runs[letter+str(seed)] for letter in 'AG')
        assert a['dlls']==b['dlls'] and a['seed']==b['seed']==seed
        assert a['profile'].endswith('-10') and b['profile'].endswith('-11')
    recovery = read(DATA/'recovery.json')['G41719']
    assert recovery['start']==5000 and recovery['tick']==6000
    assert (recovery['stateHash'],recovery['controllerStateHash'])==(runs['G41719']['state'],runs['G41719']['controller'])
    groups = {r['run']:r for r in rows('worlds')}
    assert groups.keys()==runs.keys()
    details = {k:rows(k) for k in ('markets','city','pairs','sectors','actors','activity')}
    for k,r in groups.items():
        subset = lambda name:[x for x in details[name] if x['run']==k]
        count = lambda lines,field:sum(int(x[field] or 0) for x in lines)
        assert len(subset('actors'))==10 and len(subset('sectors'))==8 and len(subset('markets'))==47
        assert costs['runs'][k]['state']==runs[k]['state']
        for field in ('operating','capital','investment','lessSupport'):
            assert int(r[field])==count(subset('actors'),field+'Minor')
        assert int(r['after'])==int(r['operating'])-int(r['investment'])
        assert int(r['paid'])==count(subset('sectors'),'salesMinor')
        assert int(r['production'])==count(subset('markets'),'ProductionCompleted')
        assert int(r['noInput'])==sum(json.loads(x['reasons']).get('NoInputs',0) for x in subset('actors'))
        assert int(r['lineTicks'])==count(subset('actors'),'lineTicks')
        city, = subset('city')
        assert int(city['funded'])==int(city['expired'])+sum(json.loads(city['wallet']))+int(city['spend'])
        assert sum(json.loads(city['ledger']).values())==int(city['regular'])+int(city['other'])
        for key,column in [('checks','purchases'),('collected','collected'),('local','minor')]:
            assert count(subset('pairs'),column)==int(r[key])
        if subset('activity'):
            assert count(subset('activity'),'delivered')==int(r['collected'])
    recipes,prices = rows('costs/recipes'),rows('costs/prices')
    assert len(recipes)==2*102*6 and len(prices)==94
    assert len({(x['profile'],x['recipe'],x['source']) for x in recipes})==len(recipes)
    for r in recipes:
        amount = lambda f:float(r[f])
        cash = 'raw components packing extraction machineService energy payroll driver road vehicleService service storage idle'.split()
        assert abs(sum(map(amount,cash))-amount('cost'))<.001
        assert abs(amount('cost')+amount('operating')+amount('tax')-amount('gross'))<.001
        assert abs(amount('unitCost')*amount('quantity')-amount('cost'))<.01
        assert amount('capacity1000')<=amount('nominal1000')+.0001
        assert (amount('operating')>=0)==(amount('minSold')<=amount('quantity'))
    for r in prices:
        assert int(r['export'])<int(r['floor'])<=int(r['normal'])<=int(r['peak'])
        if r['retailLimit']:
            assert 97*int(r['retailLimit'])<100*int(r['floor'])
        if r['feasible']=='True':
            assert int(r['minAsk'])<=int(r['maxAsk'])
    for r in rows('investments'):
        assert abs(float(r['newProfit'])-float(r['oldProfit'])-float(r['delta']))<.001
    print(len(groups),'миров,',costs['total'],'тиков,',len(recipes),'смет, сверка пройдена')


if __name__=='__main__':
    if len(sys.argv)>1:
        budget(Path(sys.argv[1]))
    check()
