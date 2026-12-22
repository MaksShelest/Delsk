"""Размеры объектов своего типа без рекурсивного приписывания общих ссылок."""
import csv
from pathlib import Path
import re
import sys

w=Path(sys.argv[1])
groups={
    'events':'SimulationEvent',
    'ledger':'LedgerEntry',
    'commands':'CommandEnvelope RecordedCommand',
    'results':'CommandResult',
    'actions':'GameAction',
    'decisions':'ControllerDecision ControllerTurn ArchivedControllerTurn BusinessDecision UtilityScore',
    'observations':'ObservationNode',
    'commerce':'CapitalOffer CapitalOfferView CapitalOfferDefinition SettlementView DemandCommodityView CapitalOrderRecord',
    'negotiations':'TradeTerms TradeNegotiation TradeRevision CardTerms',
    'samples':'ControllerSample TickSample LaborSample EmploymentView ParticipantView',
    'assets':'Inventory MoneyAccount PlotState ResourceSite RoadCell',
}
with (Path(__file__).resolve().parents[1]/'data/heap.csv').open('w') as stream:
    writer=csv.writer(stream,lineterminator='\n')
    writer.writerow(['version','group','objects','bytes'])
    for version in ('base','opt','final'):
        report=(w/(version+'.heap')).read_text().replace(',','').splitlines()
        total,objects=[int(s.split()[0]) for s in report[:2]]
        writer.writerow([version,'total',objects,total])
        data={g:[0,0] for g in groups}
        for line in report[5:]:
            m=re.match(r'\s*(\d+)\s+(\d+)\s+((Simulation|Agents)\..*?)  \[',line)
            if not m:
                continue
            name=m[3].split('.')[-1]
            for group,names in groups.items():
                if name in names.split():
                    data[group][0]+=int(m[2])
                    data[group][1]+=int(m[1])*int(m[2])
        for group,counts in data.items():
            writer.writerow([version,group,*counts])
