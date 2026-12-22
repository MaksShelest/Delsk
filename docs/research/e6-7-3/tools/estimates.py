"""Материалы и полная смета на минимальном уровне. Величины в сотых долях монеты."""
from pathlib import Path
import csv
import sys
DOC=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(DOC.parent/'e6-6/tools'))
from balance import Model

def estimate(folder):
    for v in (11,12):
        src=folder/f'real-v1-{v}.json'
        if not src.exists(): continue
        model=Model(src,{})
        model.tax=model.policy.get('city',{}).get('enterpriseTax',model.policy['salesTax'])/100
        with (DOC/'data'/f'cost-{v}.csv').open('w',newline='') as stream:
            out=csv.writer(stream,lineterminator='\n')
            cols='sector recipe product quantity cycle staff payroll energy service packing raw components extraction machineService driver vehicleService road price tax cost unitCost operating profit1000 capital return1000 perOwnerTick ownerTicks travel'.split()
            out.writerow(['source',*cols,'baseKit','importKit'])
            for k,row in model.rows.items():
                if row['version']!=1: continue
                for source in ('mixed','own','local','import','machine'):
                    m=model.estimate(k,source)
                    kit=m['inputs']
                    out.writerow([source,*[round(m[c],4) if type(m[c]) is float else m[c] for c in cols],
                        sum(model.base[i]*q for i,q in kit.items()),sum(model.quotes[i]['normal']*q for i,q in kit.items())])
                    if source=='mixed':
                        print(v,k,m['quantity'],m['cycle'],m['price'],round(m['unitCost'],1),round(m['profit1000']/100,1),round(m['perOwnerTick'],1))
if __name__=='__main__':estimate(Path(sys.argv[1]))
