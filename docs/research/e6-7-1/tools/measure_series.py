"""Проверка всех новых журналов и подключение архивных пар V5. Запуск из корня."""
from collections import Counter, defaultdict
from pathlib import Path
import csv
import json
import sys

from series import DOC, run
sys.path.insert(0,str(DOC.parent/'e6-7/tools'))
from measure import inspect, table

DATA = DOC/'data'
PAST = DOC.parent/'e6-7/data'
MAPPING = {'A':'A','B':'C','D':'B','E':'D'}
OLD = run.read(PAST/'runs.json')
KINDS = {p['id']:p['technical'] for p in run.read(run.CFG/'npc-policies.json')}
TABLES = ('worlds','commerce','pairs','sectors','performance')


def cached(out, key, old):
    for name in TABLES:
        with (PAST/(name+'.csv')).open() as f:
            out[name].extend(dict(row,run=key) for row in csv.DictReader(f) if row['run']==old)
    return dict(OLD['worlds'][old], source='E6.7/'+old)


def fresh(out, folder, version):
    key = folder.name
    meta = inspect(folder, out, kind=KINDS[version], participants=out['participants'])
    diag = run.read(folder/'run/economy-diagnostics.json')
    haul = {k:v for k,v in diag['ownerHaul'].items() if k not in ('current','examples')}
    measures, causes, missing = Counter(), Counter(), Counter()
    for window in diag['industrial']['windows']:
        for a in window['actors'].values():
            causes.update(a['idleCauses'])
            missing.update(a['missingItems'])
            measures.update({k:v for k,v in a.items() if k.startswith('owner') or k in (
                'starvedTicks','starvedWithStock','starvedNoTruck','logisticsMinor','productSalesUnits')})
    assert sum(measures[k] for k in ('ownerIdleTicks','ownerTravelTicks','ownerSaleTicks',
             'ownerHandlingTicks','ownerHarvestTicks'))==60000
    assert 0<=haul['work']<=haul['potential'] and haul['combined']<=haul['trips']
    out['logistics'].append(dict(run=key, **haul, **measures))
    controllers=run.read(folder/'run/controllers.json')
    decisions, blockers = Counter(), Counter()
    for controller in controllers:
        memory=json.loads(controller['stateJson'])['memory']
        recovery=memory['economy']['recovery']
        decisions.update({k:recovery[k] for k in ('evaluations','started','postponed','abandoned')})
    for entry in diag['expansionQuotes']:
        blockers.update(entry['quote']['blockers'])
    with (folder/'run/events.jsonl').open() as f:
        events=Counter(e['type'] for e in map(json.loads,f))
    out['constraints'].append(dict(run=key, missing=missing, causes=causes, blockers=blockers,
        quotes=len(diag['expansionQuotes']), **decisions,
        **{k:events[k] for k in ('BuildingUpgraded','WorkshopOutfitCompleted','EquipmentPlaced','WageEffective',
                               'RouteConfigured','RouteCompleted','DeliveryPacked','DeliveryUnloading','DeliveryReceived')}))
    if version=='V7':
        with (folder/'run/economy-samples.jsonl').open() as f:
            for last in f:
                pass
        sample=json.loads(last)
        assert sample['tick']==6000 and len(sample['trading']['adaptive'])==10
        total=Counter()
        for actor in sample['trading']['adaptive']:
            total.update(actor['stats'])
        # Те же два счётчика есть в конечной памяти и в новых срезах Runner.
        for controller in controllers:
            for good in json.loads(controller['stateJson'])['memory']['trade']['goods']:
                total.update(shelfSold=good['soldBefore'],shelfUnitTicks=good['stored'])
        out['adaptive'].append(dict(run=key, **total))
    if key[0] in MAPPING:
        old=MAPPING[key[0]]+key[1:]
        baseline=OLD['worlds'][old]
        for field in ('state','controller','roster','scenarioWithoutVersion','profile','inputs'):
            assert meta[field]==baseline[field],(key,field)
        assert meta['hashes']==baseline['hashes'],(key,'journals')
        meta['matched']=old
    return meta


def analyse(root, keys, write=False):
    runs, dlls, out = {}, {'E6.7':OLD['dlls']}, defaultdict(list)
    for key in keys:
        v=run.PLAN['arms'][key[0]][2]
        folder=root/key
        if key[0] in 'AD' and key[1:]!='42' and not folder.exists():
            meta=cached(out,key,MAPPING[key[0]]+key[1:])
        else:
            meta=fresh(out,folder,v)
            binary=run.read(folder/'cost.json')['dlls']
            assert dlls.setdefault(meta['revision'],binary)==binary
        runs[key]=meta
        if write:
            control=runs[('A' if key[0] in 'ABCG' else 'D')+key[1:]]
            for field in ('scenarioWithoutVersion','profile','roster'):
                assert control[field]==meta[field],(key,field)
            assert control['hashes']['economy-profile.json']==meta['hashes']['economy-profile.json']
    if write:
        for name,rows in out.items():
            if name!='talks':
                table(DATA/(name+'.csv'),rows)
        run.save(DATA/'runs.json',dict(dlls=dlls,worlds=runs))
    return out


if __name__=='__main__':
    keys=[arm+str(seed) for arm in 'ABCDEF' for seed in run.PLAN['seeds']]+['G73129']
    analyse(Path(sys.argv[1]),sys.argv[2:] or keys, len(sys.argv)==2)
