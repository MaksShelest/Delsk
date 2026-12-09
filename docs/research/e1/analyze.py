"""Компактный воспроизводимый срез завершённого пилота E1."""
import argparse
from collections import Counter
import csv
import json
from pathlib import Path
import sys

sys.path.insert(0,str(Path(__file__).resolve().parents[3] / 'scripts'))
from research_city_report import stream_jsonl
from research_metrics import measure
from research_statistics import paired


def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def summarize(run, expected_tick):
    summary = read(run/'summary.json')
    diag = read(run/'economy-diagnostics.json')
    if summary['status'] != 'succeeded' or summary['tick'] != expected_tick or (
            diag['status'] != 'succeeded' or diag['stateHash'] != summary['stateHash']):
        raise ValueError(f'Нет полного проверенного результата: {run}')
    values = measure(run)
    scenario = read(run/'scenario.json')
    outputs = {recipe['outputItem'] for recipe in scenario['recipes']}
    state = read(run/'final-state.json')
    development_file = run/'development.json'
    development = read(development_file) if development_file.is_file() else {}
    paid_units = 0
    turn_types = Counter()
    busy = Counter()
    cutoff = state['elections'].get('sandboxStartedAtTick')
    for event in stream_jsonl(run/'events.jsonl'):
        phase = 'Sandbox' if cutoff is not None and event['tick'] > cutoff else 'Competitive'
        if event['type'] in ('VehiclePurchased','LogisticsTripCompleted','TransferCompleted','MovementArrived'):
            turn_types[phase,event['type']] += 1
        if event['type'] in ('CapitalSaleSettled','DeliveryReceived') and event['itemId'] in outputs and event['amountMinor'] > 0:
            paid_units += event['quantity']

    peak_cash = 0
    human_id = read(run/'manifest.json')['newGame']['humanActorId']
    with (run/'agents.csv').open(encoding='utf-8',newline='') as stream:
        for row in csv.DictReader(stream):
            busy[row['busy']] += 1
            if int(row['actor_id']) != human_id:
                peak_cash = max(peak_cash, int(row['cash_minor']))

    phases = {}
    totals = Counter()
    for phase, observed in diag['phases'].items():
        work, ticks = observed['advancedWorkshopTicks'], observed['workshopTicks']
        totals.update(work=work,workshopTicks=ticks,employed=observed['employedTicks'],ticks=observed['ticks'])
        phases[phase] = dict(ticks=observed['ticks'],workshopTicks=ticks,advancedWorkshopTicks=work,workingPercent=100*work/ticks if ticks else None,
                            meanEmployment=observed['employedTicks']/observed['ticks'],output=observed['outputUnits'],
                            reasons=observed['ticksByReason'], transport={k:v for (p,k),v in turn_types.items() if p==phase})
    return dict(workingPercent=100*totals['work']/totals['workshopTicks'] if totals['workshopTicks'] else None,
                meanEmployment=totals['employed']/totals['ticks'],output=sum(f['produced'] for f in summary['flows']),
                paidOutputItemUnits=paid_units,operatingMinor=values.get('operatingCashProfitMinor'),peakNpcCashMinor=peak_cash,
                revenueMinor=values.get('realizedRevenueMinor'),personalIdleTicks=busy['False'],
                cashCapitalSpendingMinor=(values.get('fullEconomy') or {}).get('roi',{}).get('observedCapitalCashMinor'),
                xp=sum(row['xp'] for row in development.get('grants', [])) if development else None,
                maximumProductionLevel=max((b['level'] for b in state['buildings'] if b['kind']=='Production'),default=0),
                stateHash=summary['stateHash'],controllerStateHash=summary['controllerStateHash'],phases=phases)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('series',type=Path)
    args = parser.parse_args()
    series = read(args.series/'series.json')
    rows, exclusions = [], []
    for job in series['jobs']:
        if job['status'] != 'succeeded' or not job.get('result'):
            exclusions.append(dict(seed=job['seed'],arm=job['arm'],reason=job['status']))
            continue
        run = args.series.parent / job['result']
        rows.append(dict(seed=job['seed'],arm=job['arm'],**summarize(run,job['ticks'])))
    scores = {arm:{row['seed']:row['workingPercent'] for row in rows if row['arm']==arm} for arm in ('arm-0','arm-1')}
    contrast = paired(scores['arm-0'],scores['arm-1'])
    print(json.dumps(dict(commit=series['commit'],commitVerified=series['commitVerified'],ticks=series['plan']['ticks'],
                          runs=rows,exclusions=exclusions,workingPercentBMinusA=contrast),
                     ensure_ascii=False,indent=2,default=str))


if __name__ == '__main__':
    main()
