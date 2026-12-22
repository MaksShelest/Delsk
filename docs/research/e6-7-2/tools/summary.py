"""Проверка компактного набора без симуляции. Построение сравнительных таблиц."""
from collections import Counter
import csv
import json
from pathlib import Path
from statistics import median,mean
import sys

DOC=Path(__file__).resolve().parents[1]
DATA=DOC/'data'
read=lambda name:json.loads((DATA/(name+'.json')).read_text())
def rows(name):
    with (DATA/(name+'.csv')).open() as f:
        return list(csv.DictReader(f))

seeds=[str(x) for x in read('design')['seeds']]
primary=seeds[:4]
shared=[seeds[0],seeds[2]]
d={}
for name in ('worlds','commerce','logistics','performance'):
    for row in rows(name):
        run=d.setdefault(row['run'],{})
        for k,v in row.items():
            if k=='run':
                continue
            if k=='reasons':
                run['busy']=json.loads(v).get('Busy',0)
            try:
                value=float(v or 0)
            except ValueError:
                continue
            run[k]=value
actors=rows('participants')
for key,r in d.items():
    group=[x for x in actors if x['run']==key]
    assert len(group)==10
    assert sum(int(x['capitalMinor']) for x in group)==r['capital']
    assert sum(int(x['elsewhere']) for x in group)==r['elsewhere']
    assert r['waiting']+r['shopHanded']==r['purchased']
    assert r['soldAfter']<=r['placed']
    assert r['advanced']+r['noInput']<=r['lineTicks'] and r['candidates']<=r['elsewhere']
    if key[0] in 'HI':
        assert r['op_recovered']<=r['op_episodes']
    r['med']=median(float(x['capitalMinor']) for x in group)
    r['rate']=100*r['noInput']/r['lineTicks']
    r['share']=100*r['elsewhere']/r['lineTicks']
    r['possible']=100*r['candidates']/r['elsewhere']
    r['fill']=100*r['work']/r['potential']
    r['deadhead']=100*r['empty']/r['distance']
    r['fulfillment']=100*r['fulfilled']/max(1,r['fulfilled']+r['breached'])
    r['wait']=r['waitTicks']/max(1,r['shopHanded'])
    r['settledPct']=100*r['shopHanded']/max(1,r['purchased'])

metrics=[
('Выпуск, шт.','production'),('Добыча, шт.','harvest'),('Из неё техникой, шт.','machineUnits'),
('Оплаченный сбыт','paid'),('Столица','exports'),('Импорт','imports'),('Операционный поток','operating'),
('После вложений','after'),('Капитал','capital'),('Среднее медиан капитала','med'),
('Капитал без двух лидеров','bottom8'),('Тики производственных линий','lineTicks'),
('Работа линии','advanced'),('Без сырья','noInput'),('Доля без сырья, %','rate'),
('Сырьё в другом месте','elsewhere'),('Доля от времени линий, %','share'),
('Комплект, место, свободный владелец','candidates'),('Доля среди InputsElsewhere, %','possible'),
('Нет коробок','boxes'),('Выход полон','full'),('Бездействие владельцев','ownerIdle'),
('Движение владельцев','travel'),('Местные платежи','local'),('Выдача и доставка, шт.','units'),
('Межотраслевые платежи','interMinor'),('Межотраслевая выдача, шт.','interUnits'),
('Покупки в лавках','shelfOrders'),('Выдано из лавок, шт.','shopHanded'),
('Выдано из купленного, %','settledPct'),('Ожидает выдачи, шт.','waiting'),
('Среднее ожидание единицы, тики','wait'),('Макс. ожидание выданной единицы','longestWait'),
('Запросы','requests'),('Отказы Busy','busy'),('Отсрочки предложены','deferredOffers'),
('Согласованы','later'),('Договоры','contracts'),('Исполнены','fulfilled'),('Просрочены','breached'),
('Исполнено среди закрытых, %','fulfillment'),('Пробы начаты','started'),('Завершены','completed'),
('Успехи','success'),('Без продаж','noSales'),('Повторы по методике V5','repeat'),('Без продаж подряд, прежняя цена','sameMiss'),
('Разных товаров в истории проб','unique'),('Регулярные выкладки после пробы','regular'),
('Результат проб, оценка','trialResult'),('Пополнения заранее','refilled'),('Доставлено заранее, шт.','placed'),
('Затем продано, шт.','soldAfter'),('Лавки с открытой позицией на финише','openAtEnd'),
('Рейсы','trips'),('С совмещением','combined'),('Со смешанным грузом','mixed'),
('Операции','tasks'),('Взвешенная загрузка, %','fill'),('Пустой пробег, %','deadhead'),
('NoPath','paths'),('Повтор того же адреса ≤120','again120'),('Тик, мс','tickMs'),
('Решения, мс','policyMs'),('Наблюдения, мс','observationMs'),('Ядро, мс','coreMs'),
('State Hash, мс','hashMs'),('Процессорное время, с','cpu'),('Выделено, МиБ','allocMiB'),
('Пиковая память процесса, МиБ','peakMiB'),('Checkpoint инспекции, байт','checkpoint')]
money=set('paid exports imports operating after capital med bottom8 interMinor local trialResult'.split())
lower=set('noInput rate elsewhere share candidates possible boxes full ownerIdle travel waiting wait longestWait busy breached noSales repeat sameMiss deadhead paths again120 tickMs policyMs observationMs coreMs hashMs cpu allocMiB peakMiB checkpoint'.split())
neutral=set('harvest imports lineTicks requests deferredOffers later contracts started completed unique openAtEnd trips combined mixed tasks'.split())
def show(x,k=''):
    if k in money:
        return f'{x/100:.2f}'
    return str(int(x)) if x==int(x) else f'{x:.3f}'
def percent(x,y):
    return f'{100*(y-x)/abs(x):+.2f}%' if x else '—'
def values(a,seeds,k):
    return [d[a+i][k] for i in seeds]

lines=[]
def add(line=''):
    lines.append(line)
def compare(a,b,seeds):
    add('| Показатель | V7 | V8 | Δ | Медиана V7 → V8 | Лучше / поровну |')
    add('|---|---:|---:|---:|---:|---:|')
    for label,k in metrics:
        x,y=values(a,seeds,k),values(b,seeds,k)
        f=mean if k in ('rate','share','possible','med','fill','deadhead','fulfillment','wait','settledPct','tickMs','policyMs','observationMs','coreMs','hashMs','cpu','allocMiB','peakMiB','checkpoint','unique') else max if k=='longestWait' else sum
        wins=sum(u>v if k in lower else u<v for u,v in zip(x,y))
        equal=sum(u==v for u,v in zip(x,y))
        score='—' if k in neutral else f'{wins} / {equal}'
        add(f'| {label} | {show(f(x),k)} | {show(f(y),k)} | {percent(f(x),f(y))} | {show(median(x),k)} → {show(median(y),k)} | {score} |')
    add()
def detail(letters,seeds):
    add('| Мир | Выпуск | Поток | Капитал | Медиана | Без сырья | В другом месте | Проверить | Местные монеты | Межотраслевые шт. | Исполнено / сорвано | Тик, мс |')
    add('|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|')
    for i in seeds:
        for a in letters:
            r=d[a+i]
            items=[show(r[k],k) for k in ('production','operating','capital','med','noInput','elsewhere','candidates','local','interUnits')]
            add('| '+' | '.join([a+i,*items,f"{r['fulfilled']:.0f} / {r['breached']:.0f}",show(r['tickMs'])])+' |')
    add()

def sector_summary():
    add('| Отрасль | Выпуск V7 → V8 | Δ выпуска | Поток V7 → V8 | Δ потока | Капитал V7 → V8 | Без сырья V7 → V8 |')
    add('|---|---:|---:|---:|---:|---:|---:|')
    data=rows('sectors')
    for sector in dict.fromkeys(x['id'] for x in data):
        def pair(k):
            return [sum(int(x[k]) for x in data if x['id']==sector and x['run'] in {letter+i for i in primary}) for letter in 'FH']
        def display(k,m=''):
            return ' → '.join(show(v,m) for v in pair(k))
        if not any(pair('starters')):
            continue
        add(f"| {sector} | {display('units')} | {percent(*pair('units'))} | {display('operatingMinor','operating')} | {percent(*pair('operatingMinor'))} | {display('capitalMinor','capital')} | {display('noInput')} |")
    add()
    add('| № | Отрасль | Медиана капитала V7 → V8 | Капитал выше у V8 в парах | Выпуск V7 → V8 | Простой владельца V7 → V8 |')
    add('|---|---|---:|---:|---:|---:|')
    for i,name in enumerate(read('design')['roster'],1):
        a={x['run']:x for x in actors if int(x['actor'])==i}
        def pair(k,f=sum):
            return [f(int(a[letter+seed][k]) for seed in primary) for letter in 'FH']
        def render(k):
            return ' → '.join(map(str,pair(k)))
        wins=sum(int(a['H'+seed]['capitalMinor'])>int(a['F'+seed]['capitalMinor']) for seed in primary)
        caps=' → '.join(show(v,'capital') for v in pair('capitalMinor',median))
        add(f'| {i} | {name} | {caps} | {wins}/4 | {render("output")} | {render("ownerIdle")} |')
    add()

add('# Парные таблицы E6.7.2')
add()
add('F и H — V7 и V8 на 1.11, C и I — на 1.10. D и E — V5 и V6 на 1.11. Денежные величины в монетах. В CSV используются сотые доли. Счётчики и деньги суммируются. Для долей, числа видов, медианы капитала и производительности приводится среднее по мирам. Для максимального ожидания взят максимум. Столбец Δ показывает относительное изменение к модулю базы. Для неопределённой базы и показателей без однозначного направления стоит прочерк. Число побед относится к парам по seed.')
add()
add('## Основные четыре пары 1.11')
add()
detail('FH',primary)
compare('F','H',primary)
add('## Отрасли и владельцы основных четырёх пар')
add()
sector_summary()
if 'H120011' in d:
    add('## Отложенная пара 1.11')
    add()
    detail('FH',[seeds[-1]])
if 'I73129' in d:
    add('## Проверка 1.10')
    add()
    detail('CI',shared)
    compare('C','I',shared)
add('## Совпадающие старты 1.11 с V5 и V6')
add()
detail('DEFH',shared)
if '--check' in sys.argv:
    expected={a+x for a in 'FH' for x in seeds}|{a+x for a in 'CIDE' for x in shared}
    assert set(d)==set(read('runs')['worlds'])==expected
    assert read('budget')['total']==sum(x['ticks'] for x in read('runs')['worlds'].values())+6000+1000+1000+read('ablation')['ticks']==120000
    assert (DOC/'TABLES.md').read_text()=='\n'.join(lines)
    print('Проверено',len(expected),'миров,',len(actors),'участников, бюджет и таблицы')
else:
    (DOC/'TABLES.md').write_text('\n'.join(lines))
