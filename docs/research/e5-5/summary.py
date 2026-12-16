"""Публикация сводных таблиц из проверенных CSV без повторного запуска симулятора."""
import csv
from collections import Counter
from pathlib import Path
import statistics

HERE = Path(__file__).resolve().parent


def read(name):
    with (HERE/(name+'.csv')).open(encoding='utf-8') as stream:
        return list(csv.DictReader(stream))


def n(value, decimals=2):
    if value in ('',None):
        return '—'
    return ('{:,.%df}' % decimals).format(float(value)).replace(',',' ').replace('.',',')


def amount(value):
    return n(int(value)/100) if value != '' else '—'


def table(headers, rows):
    def line(values):
        return '| ' + ' | '.join(str(x) for x in values) + ' |'
    return '\n'.join([line(headers),line(['---']+['---:']*(len(headers)-1)),*map(line,rows)])


def metrics(row):
    return [row['run'], n(row['busy']),n(row['technical']),n(row['starved']),n(row['employment']),
            n(row['travel']),row['batches'],n(row['outputUnits'],0),amount(row['productSalesMinor']),n(row['b2b'])]


def economy(row):
    return [row['run'],amount(row['externalSalesMinor']),amount(row['internalSalesMinor']),
            amount(row['residentPaidMinor']),amount(row['aidPaidMinor']),amount(row['payrollMinor']),
            amount(row['treasuryMinor']),amount(row['moneyMinor']),amount(row['minFreeMinor']),row['population']]


def fleet(row):
    return [row['run'],row['cars'],row['machines'],row['firstVehicleTick'] or '—',row['trips'],
            n(row['load']), row['maxWait'], row['endWait'],row['levels'],row['roadImprovements']]


def group(key,rows):
    return [r for r in rows if r['run'].startswith(key) and r['run'][len(key):].isdigit()]


def indicators(group_id,summary):
    fields = {'busy':'Загрузка, %','technical':'Техническая, %','starved':'Без сырья, %',
              'employment':'Работают, %','roster':'Штат, %','batches':'Партии','outputUnits':'Выпуск',
              'productSalesMinor':'Оплаченная продукция','externalSalesMinor':'Экспорт',
              'internalSalesMinor':'Между предприятиями','b2b':'Доля B2B, %','residentPaidMinor':'Жители',
              'aidPaidMinor':'Помощь','travel':'В дороге, %','cars':'Автомобили','machines':'Добывающие машины'}
    for d in summary:
        if d['group']!=group_id or d['field'] not in fields:
            continue
        def value(k):
            return n(float(d[k])/(100 if d['field'].endswith('Minor') else 1))
        yield [fields[d['field']],value('mean'),value('median'),value('minimum'),value('maximum'),
               value('sd'),d['positive']+'/'+d['n']]


def timeline(worlds,root):
    prior=Counter()
    for r in sorted((r for r in worlds if r['run']==root or r['run'].startswith(root+'-')),
                    key=lambda r:int(r['ticks'])):
        current=Counter({k:int(r[k]) for k in ('cpuMs','batches','productSalesMinor','ledger','advancedTicks',
                                                'lineTicks','workingTicks','populationTicks','ticks','internalSalesMinor')})
        delta=current.copy()
        delta.subtract(prior)
        yield [r['run'],n(delta['batches'],0),amount(delta['productSalesMinor']),amount(delta['internalSalesMinor']),
               n(100*delta['advancedTicks']/delta['lineTicks']),n(100*delta['workingTicks']/delta['populationTicks']),
               n(delta['ledger'],0),n(delta['cpuMs']/delta['ticks'],3),r['peakMiB']]
        prior=current


def compare(worlds, roster):
    """По одному результату каждого профиля на seed. Повторы не увеличивают вес города."""
    lookup = {w['run']:w for w in worlds}
    metrics = [('busy','Загрузка'), ('technical','Техническая'), ('employment','Занятость'),
               ('starved','Без сырья'), ('travel','В дороге'), ('batches','Партии'), ('outputUnits','Выпуск'),
               ('productSalesMinor','Оплаченная продукция'), ('externalSalesMinor','Экспорт'),
               ('internalSalesMinor','Местные поставки'), ('b2b','Доля B2B'),
               ('residentPaidMinor','Покупки жителей'), ('aidPaidMinor','Помощь'),
               ('payrollMinor','Зарплата'), ('minFreeMinor','Мин. остаток'),
               ('cars','Авто'), ('machines','Машины'), ('delegatedLegs','Плечи водителей'),
               ('maxWait','Наибольшее ожидание'), ('endWait','Ожидание в конце')]
    def value(r,k):
        return float(r[k])/(100 if k.endswith('Minor') else 1)
    def start(run):
        return [(r['actor'], r['industry'], r['x'], r['z']) for r in roster if r['run']==run]
    def delta(k, before, after):
        return value(after,k)-value(before,k)
    def signed(x):
        return ('+' if x>0 else '')+n(x)
    text = ['# Парный опыт на одинаковой карте',
        'Длинный тракт v3, 10 000 тиков. P — экономика 1.2. Повтор D42 обозначен repeat, остальные повторы основной группы — Z. '
        'V — отдельная проверочная группа. Все члены пар прошли на сборке audit, в режиме detail. '
        'Проверены одинаковые точки старта и отрасли. Разность равна 1.3 минус 1.2. Для долей она выражена в процентных пунктах. '
        'В столбцах со счётчиками и деньгами указаны изменения в единицах и монетах. '
        'Мин. остаток — наименьшая свободная сумма среди предпринимателей на конец наблюдения.',
        'В колонке «Совпало» сравниваются 1.3 в основной серии и её повтор на сборке audit. '
        'Требуется полное совпадение конфигурации, профиля, хешей команд и состояния. '
        'V выполнялась сразу на audit. Её повторы в объём опыта не входят. [Строки опытов и хеши](worlds.csv)']
    for code, title in [('D','Восемь основных городов'),('V','Пять независимых городов')]:
        pairs=[]
        lines=[]
        for r in sorted(group(code,worlds),key=lambda w:int(w['seed'])):
            seed=r['seed']
            ids=['P'+seed,r['run'] if code=='V' else ('repeat' if seed=='42' else 'Z'+seed)]
            if any(k not in lookup for k in ids):
                continue
            before,after=(lookup[k] for k in ids)
            for k in ('seed','ticks','mode','count','map','recording','build'):
                assert before[k]==after[k],(ids,k)
            assert start(ids[0])==start(ids[1]),ids
            assert before['profileSha']!=after['profileSha']
            same=all(r[k]==after[k] for k in ('hash','commands','configHash','profileSha'))
            lines.append([seed,*ids,'—' if code=='V' else ('да' if same else 'нет'),n(before['busy']),n(after['busy']),
                          *[signed(delta(k,before,after)) for k in ('busy','employment','starved','batches','productSalesMinor')]])
            pairs.append((before,after))
        if not pairs:
            continue
        text.append('## '+title)
        text.append(table(['Seed','1.2','1.3','Совпало','Загр. 1.2','Загр. 1.3','Δ загр.','Δ занятости',
                           'Δ без сырья','Δ партий','Δ продаж'],lines))
        rows=[]
        for k,title in metrics:
            change=[delta(k,b,a) for b,a in pairs]
            avg=[statistics.mean(value(r[i],k) for r in pairs) for i in [0,1]]
            rows.append([title,*map(n,avg),signed(statistics.mean(change)),signed(statistics.median(change)),
                         signed(min(change)),signed(max(change)),n(statistics.pstdev(change)),
                         sum(x>0 for x in change),sum(x<0 for x in change)])
        text.append(table(['Показатель','1.2 сред.','1.3 сред.','Средняя Δ','Медиана Δ','Мин. Δ',
                           'Макс. Δ','σ Δ','Вырос','Снизился'],rows))
    (HERE/'pairs.md').write_text('\n\n'.join(text)+'\n',encoding='utf-8')


if __name__=='__main__':
    worlds=read('worlds')
    roster=read('participants')
    compare(worlds,roster)
    distribution=read('distribution')
    industries=read('industries')
    chapters = ['# Результаты отдельных городов',
        'Суммы в монетах. Время и загрузка в процентах. Доли округлены после расчёта. '
        '[Исходные таблицы](worlds.csv) · [Участники](participants.csv) · [Методика](protocol.md)']
    for code,group_id,title in [('D','main','Основные старты'),('V','holdout','Независимая проверка после исправлений'),
                                ('H','initialHoldout','Первая проверка до изменения закупок')]:
        selection=group(code,worlds)
        if not selection:
            continue
        chapters.append('## '+title)
        chapters.append(table(['Показатель','Среднее','Медиана','Мин.','Макс.','σ','Выше нуля'],
                              indicators(group_id,distribution)))
        subset=group(code,roster)
        local=sum(int(r['internalSalesMinor'])>0 for r in selection)
        sale=sum(int(r['productSalesMinor'])>0 for r in subset)
        levels=sum(int(r['level'])>=2 for r in subset)
        issues=sum(any(r['run']==w['run'] and not int(r['productSalesMinor']) for r in subset)
                   or int(w['endWait'])>=1000 for w in selection)
        chapters.append(f'Оплаченные местные сделки возникли в {local} из {len(selection)} городов. '
                        f'Продукцию продали {sale} из {len(subset)} предпринимателей. II уровня или выше достигли {levels}. '
                        f'В {issues} из {len(selection)} городов кто-то остался без оплаченного продукта за весь срок '
                        'или активное ожидание в конце достигло хотя бы одного окна в 1 000 тиков. '
                        'Этот признак выявляет тяжёлые остановки. Более короткие задержки видны в таблицах транспорта.')
        totals=[]
        names={'materials':'Материалы','food':'Питание','dairy':'Молочная','woodworking':'Деревообработка'}
        for i in industries:
            if i['group']!=group_id:
                continue
            count=int(i['n'])
            totals.append([names.get(i['industry'],i['industry']),count,i['II'],n(i['busy']),n(i['starved']),
                        n(int(i['batches'])/count,1),n(int(i['productSalesMinor'])/count/100),
                        amount(i['meanCapitalMinor'])])
        chapters.append(table(['Отрасль','NPC','II+','Загрузка, %','Без входа, %','Партий на NPC',
                              'Продано на NPC','Средний капитал'],totals))
        low,high=sorted(subset,key=lambda r:int(r['capitalMinor']))[::len(subset)-1]
        extremes=[]
        for r in [high,low]:
            extremes.append([r['run']+' №'+r['actor'],names.get(r['industry'],r['industry']),
                             n(r['busy']),n(r['starved']),r['batches'],amount(r['productSalesMinor']),
                             amount(r['freeMinor']),amount(r['capitalMinor'])])
        chapters.append(table(['Крайние по капиталу','Отрасль','Загрузка','Без входа','Партий','Продано','Свободно','Капитал'],extremes))

    lookup={w['run']:w for w in worlds}
    for key,label in (('D','Основные'),('V','Проверочные'),('H','До исправления'),('X','Отдельные опыты')):
        others='N1 N6 N10 N10fix N10final dense six check42 queue-10 clear-10 queue-20 clear-20 R0 R1 R2 R3 R4 valley strategic scarce manual D42stress'.split()
        part=group(key,worlds) if key!='X' else [lookup[k] for k in others if k in lookup]
        if not part:
            continue
        chapters.append('## '+label+' по мирам')
        chapters.append(table(['Мир','Загрузка','Техн.','Без входа','Работают','В пути','Партии','Выпуск','Продано','B2B, %'],map(metrics,part)))
        chapters.append(table(['Мир','Экспорт','B2B','Жители','Помощь','Зарплаты','Казна','Все счета','Мин. свободно','Население'],map(economy,part)))
        chapters.append(table(['Мир','Авто','Добыча','Первое авто','Рейсы','Заполнение','Макс. ожид.','В конце','Уровни по ID','Улучшения'],map(fleet,part)))
    chapters.append('## Длинные серии')
    chapters.append('Каждая строка охватывает только очередные 10 000 тиков. Память — накопленный максимум процесса. '
                    'CPU на тик включает работу Runner и формирование отчёта. В D42 и D43 работают три предпринимателя, в solo один. Для сравнения former — D42 с профилем 1.2. time12 и time13 — одновременный запуск обоих профилей на последней сборке.')
    for root in ('D42','D43','former','time12','time13','solo'):
        chapters.append(table(['Срез','Партии','Продано','B2B','Загрузка','Занятость','Проводки','мс CPU/тик','Пик, МиБ'],
                            timeline(worlds,root)))
    results=[r for r in worlds if r['prefix']=='False']
    counts=Counter(r['build'] for r in results)
    chapters.extend(['## Объём основной матрицы',
        table(['Сборка','Запуски','Тики'],[[name,count,n(sum(int(r['ticks']) for r in results if r['build']==name),0)] for name,count in counts.items()]),
        f"Всего завершено {len(results)} запусков на {n(sum(int(w['ticks']) for w in results),0)} тиков. "
        'Включены отбор и контрольные повторы. Продолжения и срезы отдельно не прибавлены. За пределами таблицы остаются лабораторные, клиентские и подготовленные диагностические проверки.'])
    (HERE/'metrics.md').write_text('\n\n'.join(chapters)+'\n',encoding='utf-8')
