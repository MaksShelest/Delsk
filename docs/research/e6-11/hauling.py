"""Сопоставление диагностики добычи с доступными владельцу средствами вывоза."""
from argparse import ArgumentParser
import csv
import json
from pathlib import Path
from proof import save
from trade import Archive


def inspect(path, signals):
    with Archive(path/'run'/'decisions.dag.zip') as ar:
        for signal in signals:
            tick, actor, plant = (int(signal[k]) for k in ('tick','actor','plant'))
            item = signal['item']
            index = next(ar.find(actor,tick,tick))
            turn = ar._entry('turns',index)
            def view(field):
                ident = ar.fields.index(json.dumps(field).encode()+b':')
                return json.loads(ar._render(turn['roots'][ident]))
            receiver = next(p['inputId']['value'] for p in view('enterprises') if p['id']['value']==plant)
            routes = view('retail')['routes']
            matches = [r for r in routes if any(not a['load'] and a['item']==item and a['inventory']==receiver
                       for s in r['plan']['stops'] for a in s['actions'])]
            assigned = [a for a in view('ownLogistics') if a['enterpriseId']['value']==plant]
            for a in assigned or [{}]:
                trip = a.get('trip') or {}
                yield dict(world=signal['world'],decision=signal['id'],actor=actor,tick=tick,plant=plant,
                           item=item,receiver=receiver,measured=signal['cycles'],matching=len(matches),
                           routes=' '.join(str(r['id']) for r in routes),
                           service=a.get('id',{}).get('value'),vehicle=a.get('vehicleId'),
                           trips=a.get('completedTrips'),reason=a.get('reasonCode'),trip=trip.get('id'),
                           cargo=trip.get('itemId'),units=trip.get('quantity'),state=trip.get('state'))


if __name__=='__main__':
    parser = ArgumentParser()
    parser.add_argument('out',type=Path)
    parser.add_argument('sources',nargs='+')
    args = parser.parse_args()
    with (args.out/'extraction-signals.csv').open() as f:
        signals = list(csv.DictReader(f))
    records = []
    for spec in args.sources:
        name, _, folder = spec.rpartition('=')
        path = Path(folder)
        records.extend(inspect(path,[s for s in signals if s['world']==(name or path.name)]))
    save(args.out/'hauling.csv',records)
