"""Автономная сводка опыта из опубликованных CSV. Все поля являются измеренными значениями."""
import csv, gzip, json, sys
from pathlib import Path


def build(root,dest):
    def rows(name,keys):
        path=root/(name+'.csv')
        with path.open(encoding='utf-8') if path.exists() else gzip.open(str(path)+'.gz','rt',encoding='utf-8') as fp:
            return [{k:r[k] for k in keys.split()} for r in csv.DictReader(fp)]

    ids='group world '
    data=dict(
        means=rows('averages','sample variant ticks owners residentsCount npc internal exports b2b coverage local load afterInvestment owners3 worlds'),
        worlds=rows('worlds',ids+'variant seed ticks npc coverage local b2b afterInvestment plants active output'),
        periods=rows('periods',ids+'end span internal exports b2b coverage local load units after'),
        owners=rows('trajectory',ids+'actor tick opening plants highest levels xp technologies made paid sales operating net'),
        products=rows('assortment',ids+'actor item units paidUnits revenue firstBatch firstSale'))
    payload=json.dumps(data,ensure_ascii=False,separators=(',',':')).replace('<',r'\u003c')
    base=Path(__file__).with_name('overview.html').read_text(encoding='utf-8')
    dest.write_text(base.replace('"__TABLES__"',payload),encoding='utf-8')


if __name__=='__main__':
    build(Path(sys.argv[2]) if len(sys.argv)>2 else Path(__file__).parent/'data', Path(sys.argv[1]))
