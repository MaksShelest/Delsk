"""Две папки окон E4.4 и каталог новой очереди. Неполное совпадение прерывает отчёт."""
import argparse
import hashlib
import json
from pathlib import Path


def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def sha(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream,'sha256').hexdigest()


parser=argparse.ArgumentParser(description=__doc__)
for name in ['base','current','old','full','output']:
    parser.add_argument('--'+name,required=True,type=Path)
args=parser.parse_args()
args.output.mkdir(exist_ok=True,parents=True)
windows=dict(builds={},identity={},measurements={})
for folder,binary,labels in [
    (args.base,'59839f8',['b1000','b15000','b19000','b19r','reference45early','reference45late']),
    (args.current,'A',['a1','a19']),
    (args.current,'diagnostics',['ad19']),
    (args.current/'c','C',['c1-1000','c2-1000','c1-19000','c2-19000','c1-repeat','c2-repeat']),
    (args.current/'final','final',['f1-1000','f2-1000','c1-15000','c2-15000','f1-19000','f2-19000','solo','pair'])]:
    for label in labels:
        data=read(folder/(label+'.json'))
        assert windows['builds'].setdefault(binary,data['binaries'])==data['binaries']
        n=data['length']
        row=dict(build=binary,workers=2 if label.startswith(('c2','f2')) else 1,start=data['tick'],warm=data['warm'],
                 ticks=n,wall=data['durations'],peakSum=data['peakRssSum'],runs=[])
        windows['measurements'][label]=row
        for run in data['runs']:
            ident={k:run[k] for k in ['state','controllers','decisions','save','turns']}
            ident.update(input=data['input'],files={k:v for k,v in run['files'].items()
                if k not in ('summary.json','manifest.json','performance.jsonl','run-progress.json','host-profile.json')})
            key=f"{row['start']}-{row['start']+n+row['warm']}"
            assert windows['identity'].setdefault(key,ident)==ident,label
            m=run['Marks']
            def delta(a,b,k='ms'):
                return round(m[b][k]-m[a][k],4)
            steady=delta('warm','steady')
            phases={k:round((v['Milliseconds']-m['warm']['phases'].get(k,{}).get('Milliseconds',0))/n,4)
                    for k,v in m['steady']['phases'].items()}
            row['runs'].append(dict(load=delta('loading','loaded'),restore=delta('loaded','restored'),
                warm=delta('run','warm'),msPerTick=round(steady/n,4),checkpoint=delta('save','saved'),export=run['export'],
                cpu=delta('warm','steady','cpu'),allocated=delta('warm','steady','allocated'),peak=m['end']['peak'],
                phases=phases))
        row['workRate']=round(len(row['runs'])*1000/max(x['msPerTick'] for x in row['runs']),2)
        print(label,[r['msPerTick'] for r in row['runs']],row['workRate'],row['wall'])
(args.output/'windows.json').write_text(json.dumps(windows,indent=2)+'\n')
for w in (1,2):
    assert read(args.current/'final'/f'check-{w}.json')==read(args.base/'check-base.json')
(args.output/'checks.json').write_text(json.dumps(read(args.base/'check-base.json'),indent=2)+'\n')
before,after=[next(root.glob('*/runs/*/1/metrics.csv')).parent for root in (args.old,args.full)]
record=read(after/'resources.json')
record['reference']={}
for key,root in [('previous',before),('current',after)]:
    progress=read(root/'run-progress.json')
    summary=read(root/'summary.json')
    assert summary['status']=='succeeded' and summary['tick']==20000
    record['reference'][key]={k:summary[k] for k in ['stateHash','controllerStateHash','controllerDecisionTurns']}
    record['reference'][key].update({k:progress.get(k) for k in ['exportMilliseconds','elapsedSeconds','peakWorkingSetBytes']})
    check=next((root.parents[2]/'checks').glob('*.json'))
    record['reference'][key]['parentSeconds']=read(check)['elapsed_seconds']
    for path in [root.parent/'1-world.save.json',*(root/f.name for f in before.iterdir()
                 if f.is_file() and f.name not in ('manifest.json','performance.jsonl','run-progress.json','summary.json'))]:
        file=path.name
        digest=sha(path)
        assert record.setdefault('identical',{}).setdefault(file,digest)==digest,file
assert record['reference']['current']['stateHash']==record['reference']['previous']['stateHash']
(args.output/'full.json').write_text(json.dumps(record,indent=2,ensure_ascii=False)+'\n')
