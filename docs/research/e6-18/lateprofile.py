"""E6.18.1. Снимки расходов до 53 000 тиков включительно, без чтения хвоста растущего файла."""
import argparse
import csv
import hashlib
import json
from pathlib import Path

HERE = Path(__file__).resolve().parent
LIMIT = 53000
DEMOLITION = 'invariant-ValidateDemolition'
PHASES = ['core-step', 'step-9', 'observations', 'policy', 'history-record',
          'sampling-including-hash', 'economy-observation', 'invariant-ValidateBilling',
          'invariant-ValidateLogisticsInvariants', DEMOLITION,
          'invariant-ValidateElectionInvariants', 'invariant-ValidateCapitalDemandInvariants']


def difference(first,last,key,measure='milliseconds'):
    a = first['phases'].get(key, {})
    b = last['phases'].get(key, {})
    return b.get(measure,0)-a.get(measure,0)


def window(a,b,ballots):
    def delta(k):
        return round(b[k]-a[k],3)
    # Обе границы после голосования. Время проверки бюллетеней выделяем
    # только там, где известны границы без продвижения счётчика шагов.
    timed = [x for x in ballots if a['tick'] < x['tick'] <= b['tick']]
    row = dict(start=a['tick'],end=b['tick'],cpu=delta('cpuSeconds'),
               simulation=delta('simulationSeconds'),allocation=delta('allocatedBytes'),
               rssMiB=round(b['workingSetBytes']/2**20,2),
               peakMiB=round(b['peakWorkingSetBytes']/2**20,2),
               pauseMs=round(b['gc']['pauseMs']-a['gc']['pauseMs'],2),
               checkpointTick=b['checkpointTick'],checkpointSeconds=delta('checkpointSeconds'),
               **{k:b['scale'][k] for k in ('events','commands','postings','turns')})
    for k in PHASES:
        row[k+'Ms'] = round(difference(a,b,k),3)
        row[k+'Bytes'] = difference(a,b,k,'allocatedBytes')
    row['demolitionCalls'] = difference(a,b,DEMOLITION,'calls')
    row['votingCalls'] = sum(x['calls'] for x in timed)
    row['votingDemolitionMs'] = round(sum(x['demolitionMs'] for x in timed),3)
    return row


def save(name,rows):
    with (HERE/'data'/name).open('w',newline='',encoding='utf-8') as output:
        writer=csv.DictWriter(output,fieldnames=rows[0].keys(),lineterminator='\n')
        writer.writeheader()
        writer.writerows(rows)


def extract(root):
    cost=json.loads((root/'cost.json').read_bytes())
    assert cost['revision'].startswith('24dffdac')
    args=cost['command']
    for switch,value in [('--decision-journal','off'),('--checkpoint-interval','45000'),
                         ('--indexed-history','true'),('--host-profile','true')]:
        assert args[args.index(switch)+1]==value
    digest=hashlib.sha256()
    points={}
    votes=[]
    last=None
    with (root/'run'/'performance.jsonl').open('rb') as stream:
        for line in stream:
            digest.update(line)
            row=json.loads(line)
            tick=row['tick']
            assert str(row['seed'])=='42' and row['startTick']==0 and row['researchMode']=='fast'
            if last and last['status']=='voting' and row['status']=='running' and last['tick']==tick:
                votes.append(dict(tick=tick, calls=difference(last,row,DEMOLITION,'calls'),
                                  events=row['scale']['events'],demolitionMs=round(difference(last,row,DEMOLITION),5),
                                  cpu=round(row['cpuSeconds']-last['cpuSeconds'],5)))
            if tick%1000==0 and tick==row['scale']['tick'] and row['status']=='running':
                points[tick]=row
                if tick==LIMIT: break
            # Не теряем бюллетени, если во время голосования пришла ещё одна
            # промежуточная строка с тем же тиком.
            if not (last and last['status']==row['status']=='voting' and last['tick']==tick):
                last=row
    rows=[window(points[t-1000],points[t],votes) for t in range(1000,LIMIT+1,1000)]
    save('perf-long.csv',rows)
    save('perf-voting.csv',votes)
    print('SHA-256 файла по границу включительно',digest.hexdigest())
    print('ConfigHash',points[LIMIT]['configHash'])
    print('Simulation.Core',cost['dlls']['Simulation.Core.dll'])
    print('Research.Runner',cost['dlls']['Research.Runner.dll'])


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('root',type=Path)
    extract(parser.parse_args().root)
