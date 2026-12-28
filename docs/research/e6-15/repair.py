"""Физическая выдача, публикации и накопленный долг. Ключи из осмотра относятся к одной точке."""
from collections import Counter
import csv
import gzip
import json
from pathlib import Path
import sys
import zipfile


def meters(read, scenario, state):
    # Ищем массив счётчиков в потоке блоков без разворачивания всей истории в память.
    rules = scenario['economy']['industry']
    buffer = b''
    for chunk in json.loads(json.loads(read('recovery.json'))['payloadJson']):
        data = read('recovery.json.parts/'+chunk['sha256']+'.gz')
        buffer += gzip.decompress(data)
        marker = buffer.find(b'"meter":[')
        if marker < 0:
            buffer = buffer[-2048:]
            continue
        begin = buffer.rfind(b'"equipment":[',0,marker)
        if begin < 0:
            raise ValueError('Не найден раздел обслуживания')
        try:
            rows, _ = json.JSONDecoder().raw_decode(buffer[begin+len(b'"equipment":'):].decode(errors='ignore'))
        except json.JSONDecodeError:
            continue
        owners = {r['id']['value']:r['ownerId']['value'] for k in ('enterprises','equipment') for r in state[k]}
        den = dict(plant=200*rules['supply']['serviceTicks'],vehicle=80000*rules['truckDistance'],
                   machine=100*rules['machineTicks'])
        for r in rows:
            if r['kind'] not in den:
                continue
            d = den[r['kind']]
            for i, item in enumerate(('lubricant','spare'),2):
                spent, debt = r['used'][i], r['meter'][i]
                if r['kind']!='plant':
                    total = r['distance']*rules['vehicleUse'] if r['kind']=='vehicle' else r['work']*rules['mineUse']
                    assert total == spent*d+debt
                yield owners.get(r['id'],0),r['kind'],item,spent,debt//d
        return
    raise ValueError('Нет счётчиков')


def evidence(name, read, stream, checkpoint):
    result = json.loads(read('run/summary.json'))
    end = result['tick']
    if name in ('H42','G42','K42'):
        controls = csv.DictReader((Path(__file__).parent.parent/'e6-13-1/data/diagnostics.csv').open())
        assert end==70000 and next(x['state'] for x in controls if x['world']==name)==result['stateHash']
    state = json.loads(read('run/final-state.json'))
    ids = {x['id']['value']:'plant' for x in state['enterprises']}
    ids.update({x['id']['value']:'machine' for x in state['equipment']})
    counts = {(start,n):Counter() for start in [0,end-10000] for n in range(1,12)}
    early = Counter()
    with stream('run/events.jsonl') as f:
        for raw in f:
            if b'"UrgentDispatch"' in raw:
                key='urgent'
            elif b'"itemId":"spare"' not in raw and b'"itemId":"lubricant"' not in raw:
                continue
            elif b'"MaintenanceUsed"' in raw:
                key='issue'
            elif b'"DemandChanged"' in raw:
                key='need'
            elif b'"ImportPurchased"' in raw:
                key='foreign'
            else:
                continue
            x=json.loads(raw)
            item=x['itemId']
            q=x['quantity']
            k=ids.get(x['entityId'],'vehicle')
            if key=='issue' and x['tick']<=end-10000:
                early[k,item]+=q
            for start in [0,end-10000]:
                if x['tick']<=start:
                    continue
                r=counts[start,x['actorId']['value']]
                if key=='urgent':
                    r['urgent']+=1
                elif key=='issue':
                    r[k+item.title()]+=q
                elif key=='foreign':
                    r[item+'Imports']+=q
                    r[item+'Minor']+=x['amountMinor']
                elif item=='spare' and q>0:
                    r['ads']+=1
    cols=['urgent','ads']+[k+v for v in ['Spare','Lubricant'] for k in ['plant','machine','vehicle']]+[
        i+k for i in ['spare','lubricant'] for k in ['Imports','Minor']]
    for (start,n),r in counts.items():
        yield ['service',name,start,n,*(r[k] for k in cols)]
    if not checkpoint:
        return
    check=Counter()
    for _,k,item,used,due in meters(read,json.loads(read('run/scenario.json')),state):
        check[k,item,'paid']+=used
        check[k,item,'due']+=due
    for (kind,item),n in sorted(early.items()):
        assert n==check[kind,item,'paid'],(kind,item,n,check[kind,item,'paid'])
    for k,i,v in sorted(check):
        if v=='paid':
            yield ['debt',name,end-10000,k,i,check[k,i,'paid'],check[k,i,'due']]


def collect(path):
    if path.is_file():
        with zipfile.ZipFile(path) as z:
            prefix=path.stem+'/'
            yield from evidence(path.stem,lambda f:z.read(prefix+f),lambda f:z.open(prefix+f),
                                prefix+'recovery.json' in z.namelist() and any('recovery.json.parts/' in k for k in z.namelist()))
    else:
        yield from evidence(path.name,lambda f:(path/f).read_bytes(),lambda f:(path/f).open('rb'),
                            (path/'recovery.json').exists())


if __name__=='__main__':
    writer=csv.writer(sys.stdout,lineterminator='\n')
    for folder in sys.argv[1:]:
        writer.writerows(collect(Path(folder)))
