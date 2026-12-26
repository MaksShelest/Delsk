"""Автономная сводка опыта из опубликованных CSV. Все поля являются измеренными значениями."""
import csv, gzip, json, sys
from pathlib import Path


def profits(root):
    # Две независимые оптимизации по уже готовым сметам Core. Отраслевые
    # итоги при 55% и без ограничения рынка сверяются с основной таблицей.
    result = {}
    for profile in ('before', 'after'):
        with gzip.open(root / f'recipes_{profile}.csv.gz', 'rt', encoding='utf-8') as fp:
            for r in csv.DictReader(fp):
                if r['item'] in ('drive', 'prochip', 'box'):
                    continue
                for field in ('minute', 'limitedMinute'):
                    if field == 'limitedMinute' and int(r['saleable']) == 0:
                        continue
                    key = '/'.join([profile, r['source'], r['load'], field])
                    cell = r['sector'] + r['level']
                    matrix = result.setdefault(key, {})
                    if cell not in matrix or matrix[cell][0] < float(r[field]):
                        matrix[cell] = [float(r[field]), r['recipe'], r['item'], int(r['ticks']),
                                        int(r['staff']), float(r['unitCost']), int(r['supplied']), int(r['saleable'])]
    with (root / 'sectors.csv').open(encoding='utf-8') as fp:
        for r in csv.DictReader(fp):
            if r['profile'] in ('before', 'after'):
                cells = result['/'.join([r['profile'], r['source'], '55', 'minute'])]
                cell = cells[r['sector'] + r['level']]
                assert cell[:2] == [float(r['minute']), r['program']]
    return result


def build(root,dest):
    def rows(name,keys):
        path=root/(name+'.csv')
        with path.open(encoding='utf-8') if path.exists() else gzip.open(str(path)+'.gz','rt',encoding='utf-8') as fp:
            return [{k:r[k] for k in keys.split()} for r in csv.DictReader(fp)]

    ids='group world '
    data=dict(
        profits=profits(root),
        means=rows('averages','sample variant ticks owners residentsCount npc internal exports b2b coverage local load afterInvestment owners3 worlds'),
        worlds=rows('worlds',ids+'variant seed ticks npc coverage local b2b afterInvestment plants active output'),
        periods=rows('periods',ids+'end span internal exports b2b coverage local load units after'),
        owners=rows('trajectory',ids+'actor tick opening plants highest levels xp technologies made paid sales operating net'),
        products=rows('assortment',ids+'actor item units paidUnits revenue firstBatch firstSale'))
    if (root / 'paired_cash.csv').exists():
        data['cash'] = rows('paired_cash','tick normal diagnostic difference')
        data['comparison'] = rows('paired_owners','branch actor start output sold sales operating investment net')
    payload=json.dumps(data,ensure_ascii=False,separators=(',',':')).replace('<',r'\u003c')
    base=Path(__file__).with_name('overview.html').read_text(encoding='utf-8')
    dest.write_text(base.replace('"__TABLES__"',payload),encoding='utf-8')


if __name__=='__main__':
    build(Path(sys.argv[2]) if len(sys.argv)>2 else Path(__file__).parent/'data', Path(sys.argv[1]))
