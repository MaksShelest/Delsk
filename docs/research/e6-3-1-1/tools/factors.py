"""Сравнение первого вмешательства и раздельных фактов. Измерение только по завершённым мирам."""
import csv
import hashlib
import json
from collections import Counter, defaultdict
from pathlib import Path
import sys
from series import PLAN, DOC, save, read
import report
from research_decision_archive import Archive, NAME
from research_operating import SALES
from e62_results import records


def collect(folder):
    run=folder/'run'
    moves={}
    events=Counter()
    payments=Counter()
    ranks=[]
    for row in records(run/'commands.jsonl'):
        a=row['command']['action']
        t=row['submittedAtTick']
        i=row['authenticatedActor']['value']
        kind=a['kind']
        moves[t,i]=[kind,a['itemId'] or a['equipmentTypeId'] or a['recipeId'],a['quantity'],
                    a['source']['value'],a['destination']['value'],a['target']['x'],a['target']['z'],a['offerId']]
    for e in records(run/'events.jsonl'):
        a=(e['actorId'] or {}).get('value')
        if a is None:
            continue
        if e['type'] in SALES and e['amountMinor']>0:
            payments[e['tick'],a]+=e['amountMinor']
        if e['type']=='ImportPurchased':
            events[a,e['itemId']]+=e['amountMinor']
    with (folder/'log').open() as f:
        for row in csv.reader(line for line in f if line.startswith('rank,')):
            if row[5]: ranks.append(row[1:8])
    return moves,payments,dict((str(k),v) for k,v in events.items()),ranks


def diff(control,other,start,finish):
    a,b=control[0],other[0]
    out={}
    for name,kinds in dict(action=[],order=['BuyVehicle'],deploy=['PlaceEquipment'],recipe=['SetRecipe'],
                           supply=['Harvest','Transfer','BuyImport','BuyGoods'],route=['SetItinerary']).items():
        def seq(d):
            return {k:v for k,v in d.items() if not kinds or v[0] in kinds}
        left,right=seq(a),seq(b)
        for t,i in sorted(set(left)|set(right)):
            if left.get((t,i))!=right.get((t,i)):
                out[name]=dict(tick=t,actor=i,base=left.get((t,i)),variant=right.get((t,i)))
                break
    if 'action' in out:
        first=out['action']
        tick,i=first['tick'],first['actor']
        for variant,folder in [('before',start),('after',finish)]:
            with Archive(folder/'run'/NAME) as archive:
                turns=[json.loads(archive.line(j)) for j in archive.find(i,tick,tick)]
                if not turns: continue
                turn=turns[0]
                d=turn['decision']
                observed=json.dumps(turn['observation'],sort_keys=True).encode()
                out[variant]=dict(hash=hashlib.sha256(observed).hexdigest(),goal=d['goal'],
                                  business=d.get('business'),candidates=d.get('candidates'))
    # Первый накопленный разрыв оплат >= 10 монет у одного продавца после расчётов границы.
    gaps=Counter()
    for t,i in sorted(set(control[1])|set(other[1])):
        gaps[i]+=control[1][t,i]-other[1][t,i]
        if gaps[i]>=1000:
            out['receiptGap']=dict(tick=t,actor=i,minor=gaps[i])
            break
    return out


if __name__=='__main__':
    root,old,out=map(Path,sys.argv[1:])
    keys=['TB','TC','TP',*[k for k in PLAN['isolation'] if (root/k/'cost.json').exists()]]
    folders={k:(root if k in PLAN['isolation'] else old)/k for k in keys}
    items={k:collect(f) for k,f in folders.items()}
    result={}
    for k in keys:
        stats=defaultdict(list)
        report.summarize(k,folders[k].parent,stats,extra_v2=tuple(report.KINDS))
        report.enrich(folders[k]/'run',k,stats)
        e=stats['experiments'][0]
        m={a:e[a] for a in ('operatingCash','capital','sales','investment','imports','machineUnits','transportCycles','output')}
        m['industry']={r['industry']:r['operatingCash'] for r in stats['industries']}
        m['importsByOwner']=items[k][2]
        m['firstCapital']=items[k][3][:2]
        m['capitalRounds']=len(items[k][3])
        m['relativeToB']=diff(items['TB'],items[k],folders['TB'],folders[k])
        result[k]=m
        print(k,*(m[k] for k in ('operatingCash','machineUnits','transportCycles','capitalRounds')),m['industry'],str(m['relativeToB'].get('action'))[:85],flush=True)
    if 'T5' in keys: result['C_vs_T5']=diff(items['T5'],items['TC'],folders['T5'],folders['TC'])
    save(out/'factors.json',result)
