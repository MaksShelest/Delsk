"""Среднее, медиана и направленные парные сравнения. 120011 не участвует в подборе и средних."""
from pathlib import Path
from statistics import mean,median
import csv
import json

DOC=Path(__file__).resolve().parents[1]
DATA=DOC/'data'
seeds=['42','41719','73129','93047']
arms='ABCD'


def rows(name):
    with (DATA/(name+'.csv')).open() as f:
        for row in csv.DictReader(f):
            yield {k:(float(v) if v and v.lstrip('-').replace('.','',1).isdigit() else v) for k,v in row.items()}


def show(x):
    return '—' if x is None else format(x,',.2f').replace(',',' ').replace('.',',')


def divide(a,b):
    return 100*a/b if b else 0


def aggregate():
    results={}
    for file in ('worlds','consumption','transport','commerce','performance','municipal','logistics'):
        for r in rows(file):
            v=results.setdefault(r['run'],{})
            if file=='worlds':
                v.update(output=r['production'],sales=r['paid']/100,exported=r['exports']/100,imported=r['imports']/100,
                    flow=r['operating']/100,after=r['after']/100,capital=r['capital']/100,median=r['median']/100,
                    investment=r['investment']/100,active=divide(r['advanced'],r['lineTicks']),noInputs=divide(r['noInput'],r['lineTicks']),
                    travel=divide(r['travel'],60000),business=r['local']/100,local=(r['local']+r['residents'])/100)
            elif file=='consumption':
                v.update({k:(r[k] or 0)/100 for k in ('gross','net','budget','spent','unspent','wallet','reserve','savings','expired')})
                v.update({k:r[k] for k in ('units','transactions','variety','coverage','covered','substituted','cheesePct','bread','cheeseUnits')})
                v.update(share=divide(r['spent'],r['net']),outside=r['pendingOrOutside']/100)
            elif file=='transport':
                v.update(cycles=r['cycles'],loaded=divide(r['work'],r['potential']),empty=divide(r['empty'],r['distance']),
                    paidDrivers=r['drivers']/100,trip=r['moves']/r['trips'],cycleTicks=r['cycleTicks']/max(r['cycles'],1),
                    savingsLocal=r['localSavingMinor']/100,deliver=r['deliveryTicks']/max(r['fulfilled'],1))
            elif file=='commerce':
                v.update(contracts=r['contracts'],fulfilled=r['fulfilled'],breached=r['breached'],deliveries=r['paidMinor']/100,
                    reliable=divide(r['fulfilled'],r['contracts']),onQuoted=r['onQuoted']/100,importList=r['importList']/100)
            elif file=='performance':
                v.update({k:r[k] for k in ('tickMs','hashMs','observationMs','coreMs','policyMs','peakMiB','cpu','exportSeconds')})
                v.update(checkpointMiB=r['checkpoint']/2**20,allocated=r['allocMiB']/6000)
            elif file=='municipal':
                v.update({k:r[k]/100 for k in ('tax','enterprise','withheld','structural','closing','assets','regularExTax','salary','social','orders')})
            elif file=='logistics':
                v.update(paths=r['paths'],again120=r['again120'])
    return results


groups={
    'Бизнес':dict(output='Выпуск, ед.',sales='Продажи товаров',exported='Столица',imported='Импорт',business='Между фирмами',
        deliveries='В том числе поставки по договорам',local='Фирмы и население',flow='Операционный поток',
        investment='Вложения',after='После вложений',capital='Капитал города у фирм',median='Медиана капитала фирмы',
        active='Тики работы линий, %',noInputs='Простой без сырья, %'),
    'Жители':dict(gross='Начислено',withheld='Удержано',net='Чистый доход',budget='Направлено на покупки',spent='Потрачено',
        share='Расход / чистый доход, %',unspent='Осталось',wallet='В кошельках',expired='Истёкшие лимиты',
        outside='Вне распределения',reserve='Резерв 1.12',savings='Накопления 1.12',transactions='Платежи',units='Товарные единицы',
        variety='Разные товары',bread='Хлеб, ед.',cheeseUnits='Сыр, ед.',cheesePct='Сыр в расходах, %',covered='Покрытые порции',
        coverage='Покрытие питания, %',substituted='Замещение, порций'),
    'Казна':dict(tax='Налоги всего',enterprise='С предпринимателей',withheld='С работников',regularExTax='Другие регулярные доходы',
        assets='Продажа активов и строительство',salary='Администрация и коммунальные службы',social='Социальные службы',
        orders='Закупки',structural='Структурное сальдо',closing='Конечная казна'),
    'Логистика и договоры':dict(travel='Время владельца в пути, %',trip='Тики движения / рейсы владельцев',
        loaded='Использованная провозная работа, %',empty='Пустой пробег, %',cycles='Завершённые автоциклы',
        cycleTicks='Тики / автоцикл',paidDrivers='Оплата на маршрутах',paths='NoPath',again120='Повтор за 120 тиков',
        contracts='Договоры',fulfilled='Исполнено',breached='Нарушено',reliable='Доля исполненных, %',deliver='Доставка, тиков',
        onQuoted='Цена доставленных товаров',importList='Те же товары по прайсу импорта',savingsLocal='Экономия лавок по прайсу'),
    'Производительность':dict(tickMs='Активные мс / тик',hashMs='Хеш, мс',observationMs='Наблюдения, мс',coreMs='Ядро, мс',
        policyMs='Политики, мс',cpu='CPU, с',peakMiB='Пиковая память, МиБ',checkpointMiB='Точка t6000, МиБ',
        allocated='Выделения, МиБ / тик',exportSeconds='Экспорт, с')}


def report():
    data=aggregate()
    lines=['# Парные измерения','', 'Четыре seed. В ячейках среднее и медиана по мирам. Отложенная пара вынесена отдельно. Суммы в монетах. Доли усреднены по мирам. Для 1.11 резерв и накопления нового типа отсутствуют.','']
    with (DATA/'pairs.csv').open('w',newline='') as f:
        writer=csv.writer(f,lineterminator='\n')
        writer.writerow(['metric','pair','before','after','delta','deltaPct','medianDelta','higher','equal','lower',*seeds])
        for title,keys in groups.items():
            lines+=['## '+title,'','| Показатель | A | B | C | D | A120011 | D120011 |','|---|---:|---:|---:|---:|---:|---:|']
            for k,name in keys.items():
                values={a:[data[a+s][k] for s in seeds] for a in arms}
                cols=['—' if k in ('reserve','savings') and a in 'AB' else show(mean(values[a]))+' / '+show(median(values[a])) for a in arms]
                lines+=['| '+' | '.join([name,*cols,*['—' if a=='A' and k in ('reserve','savings') else show(data[a+'120011'][k]) for a in 'AD']])+' |']
                for x,y in ('AB','AC','CD','AD'):
                    changes=[b-a for a,b in zip(values[x],values[y])]
                    avg=mean(values[x])
                    row=[k,x+y,avg,mean(values[y]),mean(changes),100*mean(changes)/abs(avg) if avg else None,median(changes),
                         sum(v>0 for v in changes),changes.count(0),sum(v<0 for v in changes),*changes]
                    writer.writerow([round(v,5) if isinstance(v,float) else v for v in row])
            lines+=['']
    lines+=['## Отрасли','', 'Средние по городу за 6 000 тиков. Группа задаётся стартовой специализацией владельца. Загрузка измеряется долей активных тиков линий. Договоры входят в местную торговлю.','',
        '| Отрасль | Группа | Выпуск | Работа, % | Без сырья, % | Выручка | Лавки B2B | Договоры | Жители | Столица | Импорт | Налог | Вложения | Поток | Капитал | Циклы |',
        '|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|']
    sect=list(rows('sectors'))
    for sector in dict.fromkeys(r['id'] for r in sect):
        for arm in arms:
            batch=[r for r in sect if r['id']==sector and r['run'] in [arm+s for s in seeds]]
            def avg(k):return mean(r[k] for r in batch)
            values=[avg('units'),*(mean(divide(r[k],r['lineTicks']) for r in batch) if avg('lineTicks') else None for k in ('advanced','noInput')),
                    *(avg(k)/100 for k in ('salesMinor','ShopPurchase','DeliveryPayment','ResidentPurchase','CapitalSettlement',
                    'importMinor','tax','investmentMinor','operatingMinor','capitalMinor')),avg('cycles')]
            lines+=['| '+' | '.join([sector,arm,*map(show,values)])+' |']
    (DOC/'TABLES.md').write_text('\n'.join(lines)+'\n',encoding='utf-8')


if __name__=='__main__':report()
