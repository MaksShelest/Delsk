"""Перенос стиля V5 без доступа контроллера к следующему миру."""
from collections import Counter
import json
from pathlib import Path
from statistics import median
import sys
from measure66 import DOC, read, sha, table

CAPEX = set('PlotPurchase ParcelPurchase Construction BuildingUpgrade WorkshopOutfit WorkshopModernization VehiclePurchase EquipmentPurchase EquipmentUpgrade LogisticsPurchase LogisticsUpgrade VehicleHandlingKit LoadingPlatformUpgrade HandcartPurchase ResourcePurchase RoadConstruction'.split())
SUPPORT = set('ProvincialParcelGrant ProvincialConstructionGrant ProvincialOperatingReserve'.split())


def prefix(world):
    folder = world/'run'
    sample = next(x for x in map(json.loads,(folder/'economy-samples.jsonl').open()) if x['tick']==3000)
    accounts = {x['accountId']['value'] for x in read(folder/'final-state.json')['participants']}
    flow = Counter()
    for x in map(json.loads,(folder/'ledger.jsonl').open()):
        if x['tick']>3000:
            break
        k = x['reason'].split(':')[0]
        if x['creditAccount']['value'] in accounts and k not in SUPPORT:
            flow[k] += x['amountMinor']
        if x['debitAccount']['value'] in accounts and k not in CAPEX:
            flow[k] -= x['amountMinor']
    return dict(run=world.name,tick=3000,operating=sum(flow.values()),ledger=flow,
        median=median(p['capitalMinor'] for p in sample['participants']),capital=sum(p['capitalMinor'] for p in sample['participants']),
        **sample['trading'],hashLedger=sha(folder/'ledger.jsonl'),hashSample=sha(folder/'economy-samples.jsonl'))


root = Path(sys.argv[1])
control, selected = root/'A41719',root/'V41719-3000'
assert read(control/'cost.json')['dlls']==read(selected/'cost.json')['dlls']
assert sha(control/'run/scenario.json')==sha(selected/'run/scenario.json')
table(DOC/'data/reference.csv',[prefix(control),prefix(selected)])
