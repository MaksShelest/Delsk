#!/usr/bin/env python3
"""Локальный benchmark R3.4 на стандартной Малой долине."""
import argparse
from collections import Counter
import json
import math
from pathlib import Path
import shutil
import subprocess

from research_city_report import stream_jsonl

ROOT = Path(__file__).resolve().parents[1]
RUNNER = ROOT/'src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'


def percentiles(values):
    observed = sorted(v for v in values if v is not None)
    if not observed:
        return None
    return {'samples':len(observed),'p50':observed[math.ceil(.50*len(observed))-1],
            'p95':observed[math.ceil(.95*len(observed))-1]}


def report(folder):
    summary = json.loads((folder/'summary.json').read_text(encoding='utf-8'))
    rows = [row for row in stream_jsonl(folder/'model-decisions.jsonl') if 'trace' in row]
    sent = [row['trace'] for row in rows if row['trace']['resolution'] == 'Requested']
    done = [row for row in rows if row['trace']['resolution'] in ('ModelResolved','FallbackResolved')]
    traces = [row['trace'] for row in done]
    responses = {}
    for row in rows:
        trace = row['trace']
        if trace.get('latencyMilliseconds') is not None and (trace.get('adviceTiming') or {}).get('queueMilliseconds') is not None:
            responses.setdefault(trace['decisionId'],trace)
    served = list(responses.values())
    valid = sum((trace.get('evidence') or {}).get('parsed') is True for trace in served)
    applied = sum(trace['resolution'] == 'ModelResolved' for trace in traces)
    elapsed = summary['elapsedMilliseconds']/1000
    timing = lambda trace, key: (trace.get('adviceTiming') or {}).get(key)
    result = {
        'tick':summary['tick'],'simulationSeconds':elapsed,'requests':len(sent),
        'resolvedSlots':len(done),'servedRequests':len(served),'pendingAtEnd':len(sent)-len(done),
        'servedPerSecond':len(served)/elapsed if elapsed else None,
        'valid':valid,'recommendationsApplied':applied,'validShareOfServed':valid/len(served) if served else None,
        'appliedShareOfValid':applied/valid if valid else None,
        'coreAcceptedCommands':sum(row.get('coreAccepted') or 0 for row in done),
        'promptBytes':percentiles(timing(trace,'promptBytes') for trace in sent),
        'firstObservedRequestMilliseconds':served[0]['latencyMilliseconds'] if served else None,
        'subsequentRequestMilliseconds':percentiles(t.get('latencyMilliseconds') for t in served[1:]),
        'outcomes':dict(Counter(t['reasonCode'] for t in traces)),
    }
    for key in ('promptTokens','completionTokens','latencyMilliseconds'):
        result[key] = percentiles(trace.get(key) for trace in served)
    for key in ('queueMilliseconds','promptMilliseconds','generationMilliseconds','loadMilliseconds'):
        result[key] = percentiles(timing(trace,key) for trace in served)
    return result


def write(path, data):
    path.write_text(json.dumps(data,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--provider',choices=('ollama','openai'),required=True)
    parser.add_argument('--model',required=True)
    parser.add_argument('--endpoint',required=True)
    parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--npcs',type=int,nargs='+',choices=(1,3,5,10),default=[1,3,5,10])
    parser.add_argument('--ticks',type=int,default=180)
    parser.add_argument('--timeout-seconds',type=int,default=20)
    args = parser.parse_args()
    if not RUNNER.is_file() or not 1 <= args.timeout_seconds <= 120 or not 3 <= args.ticks <= 3600:
        parser.error('Нужна Release-сборка Research.Runner, таймаут 1–120 с и 3–3600 тиков')
    output = args.output.resolve()
    output.mkdir(parents=True,exist_ok=False)
    subprocess.run(['dotnet',str(RUNNER),'--export-i6c8-profiles',
                    'config/vnext/economy.i4-mobile-equipment.json',str(output)],cwd=ROOT,check=True)
    shutil.copyfile(ROOT/'config/vnext/balance.b1.json',output/'balance.b1.json')
    results = {}
    for count in dict.fromkeys(args.npcs):
        population = max(count,3)
        settings = output/f'model-{count}.json'
        game = output/f'game-{count}.json'
        attempt = output/f'npc-{count}'
        write(settings,dict(timingPolicy='async-advisory-v1',hybridActors=list(range(2,count+2)),
              runtime=dict(queueCapacity=3,timeoutMilliseconds=args.timeout_seconds*1000),
              **{('openAi' if args.provider == 'openai' else 'ollama'):
                 dict(endpoint=args.endpoint,model=args.model,maximumOutputTokens=192)}))
        write(game,dict(npcCount=population,seed=100,difficulty='Medium',startingIndustry='food'))
        with (output/f'npc-{count}.log').open('wb') as log:
            subprocess.run(['dotnet',str(RUNNER),'--script','hybrid','--mode','paced','--ticks',str(args.ticks),
                            '--scenario','scenarios/vnext/compact-valley-i6c8c.json','--new-game',str(game),
                            '--economy',str(output/'i6c8d.json'),'--model-mode',args.provider,
                            '--model-config',str(settings),'--human-ballot','self','--output',str(attempt)],
                           cwd=ROOT,stdout=log,stderr=subprocess.STDOUT,check=True)
        results[count] = report(attempt) | {'worldNpcCount':population}
        write(output/'benchmark.json',results)
        print(f'{count} гибридных NPC: {results[count]["servedRequests"]} запросов с измеренным временем')


if __name__ == '__main__':
    main()
