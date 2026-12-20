"""Проверка опубликованных данных, без симуляции, SDK или несжатых архивов."""
from collections import Counter
import csv
from pathlib import Path
import tempfile
from pairs import main as recalculate, summary
from run import DOC, PLAN, read, save, sha

DATA=DOC/'data'


def rows(name):
    with (DATA/(name+'.csv')).open() as stream:
        return list(csv.DictReader(stream))


def verify():
    manifest=read(DATA/'manifest.json')
    runs=manifest['runs']
    design=read(DATA/'design.json')
    assert all(sha(Path(file))==value for file,value in manifest['inputs'].items())
    assert set(runs)==set(design['runs']+design['reuse']+['M1','M0'])
    cost=sum(v['ticks'] for k,v in runs.items() if k not in design['reuse'])
    assert cost+manifest['pairTicks']+manifest['recheckTicks']==manifest['used']<=PLAN['limit']
    historical=read(DOC.parent/'e6-a2/data/manifest.json')['runs']
    for k in ['TB',*design['reuse']]:
        for field in ('scenarioSha256','settingsSha256','t0Sha256','configHash','stateHash','controllerStateHash','files'):
            assert runs[k][field]==historical[k][field]
    for s in [*design['sets'],'M']:
        for field in ('scenarioSha256','settingsSha256','t0Sha256','configHash'):
            assert len({v[field] for k,v in runs.items() if k.startswith(s)})==1
    assert all(runs['M1']['controllers'][str(i)]!=runs['M0']['controllers'][str(i)] for i in range(1,7))
    exp={r['run']:r for r in rows('experiments')}
    people=rows('participants')
    for k,e in exp.items():
        p=[r for r in people if r['run']==k]
        assert int(e['players'])==len(p)==len(runs[k]['controllers'])
        assert all(runs[k]['controllers'][r['actor']]==r['version'] for r in p)
        for field in ('sales','capital','output','operatingCash','investment','paidUnits','crises','expenses','inventory'):
            assert int(e[field])==sum(int(x[field]) for x in p),(k,field)
        assert all(int(x['operatingCash'])==int(x['income'])-int(x['expenses'])+int(x['investment'])-int(x['grants']) for x in p)
    for r in rows('effects-worlds'):
        left,right=r['pair'].split('-')
        m=r['measure']
        xs=[float(exp[s+left][m])-float(exp[s+right][m]) for s in PLAN['sets']]
        assert all(float(r[k])==v for k,v in summary(xs).items())
    counts=Counter()
    for c in rows('conflicts'):
        key=c['run'],c['actor']
        counts[key,'all']+=1
        counts[key,'switched']+=c['selected'] in ('P2','P3')
        counts[key,'fallback']+=c['selected']=='P0'
    for r in rows('control'):
        key=r['run'],r['actor']
        assert counts[key,'all']==int(r['conflicts'])
        assert counts[key,'switched']==int(r['switched'])
        assert counts[key,'all']==counts[key,'fallback']+sum(int(r[k]) for k in ('completed','cancelled','active'))
        assert counts[key,'all']==counts[key,'fallback']+sum(int(r[k]) for k in ('forecasts','pending','dropped'))
    forks=read(DATA/'forks.json')
    with tempfile.TemporaryDirectory() as work:
        root=Path(work)
        for stage,version in [('pair','original'),('recheck','recheck')]:
            save(root/(stage+'-version.json'),forks[version])
        for item in forks['entries']:
            seed=item['trial']['seed']
            for name in ('pairs','recheck'):
                folder=root/name/str(seed)
                folder.mkdir(parents=True)
                first=name=='pairs'
                save(folder/'cost.json',dict(seed=seed,cost=item['trial']['cost'] if first else item['prefix']))
                if first:
                    save(folder/'result.json',item['trial'])
                else:
                    save(folder/'checked.json',item['recheck'])
                save(folder/'prediction.json',item['first' if first else 'recheck'])
        recalculate(root,root)
        for name in ('pairs.csv','effects.csv','forks.json'):
            assert sha(root/name)==sha(DATA/name)
    print(len(exp),'worlds,',len(people),'actors,',manifest['used'],'ticks verified')


if __name__=='__main__':
    verify()
