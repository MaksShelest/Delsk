"""Сверка продолжений и парных замеров. Входы описаны в README."""
import argparse
import hashlib
import json
import zipfile
from pathlib import Path

from compact import read, save
from compare import compare_prefix


def recovery(source, copy, tick, destination):
    # Перед запуском сохранить весь recovery.json*, в том числе каталог .parts.
    # Чтение снимка приборов позволяет сверить срез без остановки основного мира.
    summary=read(copy/'run/summary.json')
    diag=read(copy/'run/economy-diagnostics.json')
    ref=read(source/f'recovery.json.economy-t{tick}.json')
    assert summary['tick']==ref['tick']==tick and summary['stateHash']==ref['stateHash']
    fields=['stateHash','observedTicks','industrial','vehicles','movement','motionStart','cartTicks']
    for key in fields:
        assert ref[key]==diag[key], key
    with zipfile.ZipFile(source/f'recovery.json.decisions-t{tick}.zip') as archive:
        data=json.loads(archive.read('index.json'))
        assert data['state']==summary['stateHash']
        prefix=archive.read('prefix.jsonl')
    # Тот же отбор, что и в DecisionJournal.Pending. Короткие простои в стратегическом
    # режиме не публикуются, незавершённые партии остаются в служебном индексе.
    pending=sorted(data['open']+[x for x in data['holds'].values() if data['extended'] or x['repeats']>=60],
                   key=lambda r:r['id'])
    with (copy/'run/decision-journal.jsonl').open('rb') as f:
        assert f.read(data['length'])==prefix
        assert list(map(json.loads,f))==pending
    save(destination,'recovery-'+str(tick),[dict(continuous=source.name,replica=copy.name,tick=tick,
        stateHash=summary['stateHash'],fields=fields,prefixBytes=len(prefix),pending=len(pending),
        journalRows=prefix.count(b'\n')+len(pending),prefixSha256=hashlib.sha256(prefix).hexdigest())])


def times(sources,destination):
    samples=[]
    for source in sources:
        cost=read(source/'cost.json')
        data=source/'run'
        progress=read(data/'run-progress.json')
        assert cost['exit']==0 and progress['status']=='completed'
        metrics={'world':source.name,'tick':progress['tick'],'state':read(data/'summary.json')['stateHash'],
                 'coreDll':cost['dlls']['Simulation.Core.dll'],'runner':cost['dlls']['Research.Runner.dll'],
                 'cpu':cost['cpu'],'wall':cost['seconds'],'peakMiB':round(cost['rssKiB']/1024,2)}
        for name,value in progress['phases'].items():
            if name in ('core-step','policy','history-record','observations','decision-barrier',
                        'invariant-ValidateProductionContent','field-record-Retail','economy-snapshot',
                        'economy-observation','policy-and-feedback') or 'journal' in name or name.startswith('v2-'):
                metrics[name]=round(value['milliseconds']/1000,4)
                metrics[name+'Calls']=value['calls']
        for key in ('economy-diagnostics.json','decision-journal.jsonl','decisions.dag.zip'):
            metrics[key]=(data/key).stat().st_size if (data/key).is_file() else 0
        samples.append(metrics)
    save(destination,'paired-cost',samples)


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('workspace',type=Path)
    p.add_argument('destination',type=Path)
    p.add_argument('--prefix',action='store_true')
    a=p.parse_args()
    worlds=a.workspace/'runs'
    recovery(a.workspace/'resume20',worlds/'Resume10',20000,a.destination)
    if a.prefix:
        for copy,tick in [('Resume10',20000),('Hcurrent',10000)]:
            compare_prefix(a.workspace/'final/H42',worlds/copy,a.destination/('prefix-'+copy+'.csv'),tick)
    cases=['perfBefore','perfAfter','Hoff','Hcurrent']
    if a.prefix:
        cases+=['B42','C42','D42','E42','F42','G42','K42','H100','J100','H101','J101','H42cont']
    inputs=[worlds/n for n in cases if (worlds/n/'run/summary.json').exists()]
    if a.prefix:
        inputs.append(a.workspace/'final/H42')
    times(inputs,a.destination)
