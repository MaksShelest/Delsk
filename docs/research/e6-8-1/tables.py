"""Агрегаты по совпадающим seed. Ни один длинный мир не входит в средние за 6000."""
from collections import Counter, defaultdict
from statistics import mean
from pathlib import Path
import csv, json, sys
from collect import write, read, DATA
from costs import compare
from stages import procurement
from worlds import SEEDS

LABELS={
'A':'V9E · ×1,0','B':'V10 · ×1,0','C':'V10 · ×1,2',
'D':'T150 · 80%','E':'T170 · 70%','F':'T170 · 58,82%','G':'T170 · 100%',
'H':'Готовый · V10','I':'Готовый · план','J':'T150 · 66,67%','K':'T150 · 100%'}
SECTORS={'food':'Пищевая','dairy':'Молочная','materials':'Стройматериалы','woodworking':'Деревообработка',
         'metallurgy':'Металлургия','machinery':'Машиностроение','chemical':'Химия','electronics':'Электроника'}
ORDER='ABCDEJKFGHI'

def read_csv(path):
    if not path.is_file():return []
    with path.open(encoding='utf-8') as f:return list(csv.DictReader(f))

def value(row,key):
    return float(row.get(key) or 0)

def avg(rows,k):
    return round(mean(value(r,k) for r in rows),5) if rows else None

def add(rows,k):
    return sum(int(r.get(k) or 0) for r in rows)

def pct(a,b):
    return round(100*a/b,4) if b else None

def show(v,d=2):
    if v is None or v=='':return '—'
    return f'{float(v):,.{d}f}'.replace(',',' ').replace('.',',')

def tab(titles,rows):
    return '\n'.join('| '+' | '.join(map(str,row))+' |' for row in [titles,['---']+['---:']*(len(titles)-1),*rows])+'\n'

def report(source,dest=DATA,strict=True):
    compare(source,dest)
    origin=read(source)
    raw={x['id']:x['basePriceMinor'] for x in origin['items']}
    inputs={r['id']:r for r in origin['recipes']}
    def get(name):return read_csv(dest/(name+'.csv'))
    allcases=get('worlds')
    worlds={r['world']:r for r in allcases}
    short={k:v for k,v in worlds.items() if v['ticks']=='6000'}
    byarm={a:[r for r in short.values() if r['arm']==a] for a in ORDER}
    byarm={k:v for k,v in byarm.items() if v}
    if strict:
        assert set(byarm)==set(ORDER)
        for k,r in byarm.items():
            expect=set(SEEDS)
            assert len(r)==len(expect) and expect==set(int(x['seed']) for x in r),k
        assert {k for k in worlds if k not in short}=={'C-42-50000-fast','C-100-24000-fast','C-101-24000-fast'}
    for d in allcases:
        assert not int(d['moneyError']) and not int(d['goodsError'])
    def arm(rows,a):
        return [r for r in rows if r['world'] in short and r['world'][0]==a]
    def first(a):
        return [r for r in byarm[a] if int(r['seed']) in SEEDS[:3]]
    nums=[k for k in allcases[0] if k not in {'world','arm','seed','map','mode','ticks'}]
    aggregates=[]
    for a in byarm:
        for cohort,rows in [('complete',byarm[a]),('paired',first(a))]:
            if not rows:continue
            aggregates.append(dict(arm=a,cohort=cohort,n=len(rows),seeds=sorted(int(r['seed']) for r in rows),
                **{k:avg(rows,k) for k in nums}))
    write(dest/'averages.csv',aggregates)
    pairs=[]
    for a,b in [('A','B'),('B','C'),('A','C'),('C','D'),('C','E'),('D','E'),('H','I'),
                ('C','K'),('C','G'),('K','G'),('G','E'),('G','F'),('K','D'),('K','J'),('D','J'),('E','F')]:
        for seed in SEEDS:
            x,y=[short.get(f'{k}-{seed}-6000-fast') for k in (a,b)]
            if not x or not y:continue
            pairs.append(dict(start=a,end=b,seed=seed,**{k:round(value(y,k)-value(x,k),6) for k in nums}))
    write(dest/'deltas.csv',pairs)
    averages={r['arm']:r for r in aggregates if r['cohort']=='complete'}
    def panel(title,names):
        fields=names.split()
        return '### '+title+'\n\n'+tab(['Опыт']+[x.split('/')[1].replace('_',' ') for x in fields],
            [[a]+[show(row[k],int(d)) for k,_,d in (x.split('/') for x in fields)] for a,row in averages.items()])+'\n'
    s='# Сводка за 6000 тиков\n\nСредние арифметические по городам. Доли усреднены по мирам. H и I начинают с дополнительными активами. В таблицах показаны монеты, если не указано другое. Для эффектов на одной выборке используйте [парные разности](data/deltas.csv), всегда второй вариант минус первый.\n\n'
    s+=tab(['Опыт','Интеллект или опыт при ×1,2','Seed'],[[a,LABELS[a],', '.join(map(str,row['seeds']))] for a,row in averages.items()])+'\n'
    s+=panel('Оборот по покупателям','npc/Всего/2 fixed/По_базе/2 residents/Жители/2 municipality/Учреждения/2 b2b/B2B/2 internal/Внутри/2 ordinary/Экспорт/2 technology/Комплекты/2 domesticShare/Доля_внутри_%/2')
    s+=panel('Импорт, доходы и регулярная корзина','residentImports/Жители/2 municipalImports/Город/2 ownerImports/Бизнес/2 net/Чистый_доход/2 regular/Оплачено/2 savings/Сбережения/2 coverage/Закрыто_%/2 local/Местное_%/2 noMoney/Нет_денег_шт./1')
    s+=panel('Работа линий и простои, % времени','output/Выпуск_шт./1 batches/Партий/1 load/Работа/2 noInputs/Сырьё/2 noSpace/Место/2 noStaff/Кадры/2 paused/Отключено/2 otherIdle/Прочее/2')
    s+=panel('Занятость и бюджет','employment/Оплачено_FTE/1 actualStaff/Штат_цехов/2 activeStaff/Работали/2 unfilled/Вакансии/2 incomeTax/С_доходов/2 tax/Налоги/2 treasury/Казна/2 delta/Изменение/2 recurring/Регулярно/2')
    s+=panel('Предприниматели','beforeInvestment/Операционный/2 investment/Инвестиции/2 afterInvestment/Осталось/2 cashGrants/Поддержка/2 comparableCapital/Капитал/2 plantsPerOwner/Заводов_на_владельца/2 advancedPlants/Заводов_II+/1 second/С_несколькими/1')
    s+=panel('Транспорт и автономность','vehicles/Машины/2 autoTicks/Авто_тики/0 workTrips/Циклы/1 distance/Пробег/0 empty/Без_груза/0 emptyPct/Пустой_%/2 differentGoods/Смешанные/2 ShelfReplenished/Пополнения/1 WholesaleSale/Опт/2')
    s+='### Физические объёмы сделок\n\n'
    channels=get('turnover')
    ch='npc internal residents municipality b2b ordinary technology residentImports municipalImports ownerImports'.split()
    s+=tab(['Опыт','Всего','Внутри','Жители','Город','B2B','Экспорт','Комплект','Имп. жителей','Имп. города','Имп. бизнеса'],
        [[a]+[show(avg([r for r in arm(channels,a) if r['channel']==k],'units'),1) for k in ch] for a in byarm])+'\n'
    actual=get('actual')
    life=get('expansion')
    growth=get('development')
    owners=get('owners')
    signals=get('decisions')
    supplies=get('requests')
    orders=get('wholesale')
    procurement(worlds,growth,get('deals'),supplies,get('inputs'),orders,
                lambda name,rows:write(dest/(name+'.csv'),rows))
    s+='### Развитие бизнеса\n\n'
    timeline=[]
    for a,cases in byarm.items():
        for tick in range(1000,6001,1000):
            p=[r for r in arm(life,a) if int(r['tick'])==tick]
            assert len(p)==len(cases)*10
            actions=Counter(r['event'] for r in arm(growth,a) if int(r['tick'])<=tick)
            timeline.append(dict(arm=a,tick=tick,plants=avg(p,'plants')*10,second=sum(int(x['plants'])>1 for x in p)/len(cases),
                upgraded=sum(int(x['level'])>1 for x in p)/len(cases),**{k:actions[k]/len(cases) for k in
                ('VehiclePurchased','VehicleAssigned','WorkshopOutfitCompleted','WorkshopModernizationCompleted')}))
    write(dest/'growth.csv',timeline)
    s+='В ячейке указаны среднее число заводов, накопленные покупки транспорта и владельцы с заводом уровня II и выше. Начальные машины H и I в покупки не входят.\n\n'
    s+=tab(['Опыт']+[str(i*1000) for i in range(1,7)],
        [[a]+[' / '.join(show(r[k],1) for k in ('plants','VehiclePurchased','upgraded')) for r in timeline if r['arm']==a] for a in byarm])+'\n'
    duration=[]
    for a in byarm:
        for group,rows in [('complete',byarm[a]),('paired',first(a))]:
            if not rows:continue
            cases={x['world'] for x in rows}
            x=[r for r in actual if r['world'] in cases]
            n=add(x,'batches')
            assert n==add(rows,'batches') and add(x,'units')==add(rows,'output')
            basis=sum(int(r['batches'])*sum(raw[i['itemId']]*i['quantity'] for i in inputs[r['recipe']]['inputs']) for r in x)
            normal=sum(int(r['batches'])*inputs[r['recipe']]['fullStaffTicks'] for r in x)
            wage=add(x,'wage')
            energy=add(x,'energy')
            assert energy==sum(int(r['batches'])*inputs[r['recipe']]['energyPerBatchMinor'] for r in x),(a,energy)
            duration.append(dict(arm=a,cohort=group,n=len(rows),batches=n,units=add(x,'units'),elapsed=add(x,'elapsed')/n,
                active=add(x,'active')/n,staff=add(x,'people')/n,normal=normal/n,wage=wage/(100*n),energy=energy/(100*n),
                material=basis/(100*n),conversion=(wage+energy+basis)/(100*n),wages=avg(rows,'wages'),upkeep=avg(rows,'maintenance'),
                maintenanceQty=avg(rows,'maintenanceQty'),output=avg(rows,'output')))
    write(dest/'batches.csv',duration)
    s+='### Завершённые партии на seed 42, 100, 101, 137, 211\n\n'
    s+='Длительность от начала до окончания включительно. «Труд» и «Энергия» оплачены по журналу закрытых партий. В прямой стоимости также учтены нормативные ингредиенты по базовым ценам. Сервис цехов показан за город отдельно. Фонд оплаты цехов включает работу над незавершёнными партиями.\n\n'
    keys='normal elapsed active staff wage energy conversion wages upkeep maintenanceQty output'.split()
    s+=tab(['Опыт','T100 по составу','Прошло','Активно','Чел.·тик','Труд','Энергия','Прямые','Фонд','Сервис','Части, шт.','Выход, шт.'],
        [[r['arm']]+[show(r[k]) for k in keys] for r in duration if r['cohort']=='complete'])+'\n'
    funnel=[]
    for a,rows in byarm.items():
        w=arm(orders,a)
        f=Counter(r['outcome'] for r in w)
        stats=Counter()
        for r in arm(signals,a):stats[r['decision']]+=int(r['count'])
        req=arm(supplies,a)
        assert len(w)==add(rows,'WholesaleOffered')
        assert sum(int(x['accepted'])>0 for x in w)==add(rows,'WholesaleAccepted')
        assert f['Paid']==add(rows,'deliveredContracts')
        funnel.append(dict(arm=a,n=len(rows),needChecks=stats['Need'],buyerItems=len(req),
            published=add(req,'publications'),repeated=sum(int(x['publications'])>=2 for x in req),
            matched=sum(int(x['offers'])>0 for x in req),offered=len(w),
            reviewed=sum(bool(x['review']) for x in w),evaluations=stats['Considered'],accepted=add(rows,'WholesaleAccepted'),
            withProduction=sum(bool(int(x['accepted'])) and int(x['madeDuring'])>=int(x['minimum']) for x in w),
            assigned=sum(int(x['assigned'])>0 for x in w),collected=add(w,'purchases'),truck=add(w,'transport'),
            repeatedPayments=add(w,'repeat'),units=add(w,'units'),coins=add(w,'paid')/100,
            executionStock=stats['ExecutionStock'],executionTransport=stats['ExecutionTransport'],
            **{k:f[k] for k in ('Paid','Unneeded','Unprofitable','Stock','Transport','Money','Rejected','OpenAtEnd','NoEvidence','UnresolvedAfterAcceptance')}))
    write(dest/'funnel.csv',funnel)
    s+='### Опт, суммы по всем городам варианта\n\n'
    s+='Пары означают разные сочетания покупателя и товара внутри мира. «Повтор» слева означает повторное объявление, справа вторую и последующие оплаты одного договора. Условия договора не резервируют партию. «Выпуск» означает, что после принятия и до закрытия изготовлен хотя бы минимальный объём. Этот товар мог уйти другому покупателю.\n\n'
    keys='published buyerItems repeated matched offered reviewed accepted withProduction assigned Paid collected truck repeatedPayments units'.split()
    s+=tab(['Опыт','Заявки','Пары','Повтор','С откликом','Условия','Оценка','Принято','Выпуск','Машина','С оплатой','Оплаты','Из них машиной','Повтор','Шт.','Монеты'],
        [[r['arm']]+[str(r[k]) for k in keys]+[show(r['coins'])] for r in funnel])+'\n'
    keys='Unneeded Unprofitable Stock Transport Money Rejected OpenAtEnd UnresolvedAfterAcceptance NoEvidence'.split()
    s+=tab(['Без оплаты','Нет нужды','Невыгодно','Нет товара','Транспорт','Деньги','Отказ Core','Открыто','Принят без диагноза','Нет данных'],
        [[r['arm']]+[str(r[k]) for k in keys] for r in funnel])+'\n'
    s+='Последняя доступная оценка покупателя может предшествовать закрытию. Реальные отказы вынесены отдельно. Подробности и ограничения атрибуции приведены в [разборе опта](WHOLESALE.md).\n\n'
    # Уровень в конце периода. При нескольких направлениях владельца считаем один раз.
    installed={(x['world'],x['actor']):x for x in life if x['tick']=='6000'}
    seen=defaultdict(list)
    for x in owners:
        if x['world'] not in short:continue
        row=installed[x['world'],x['actor']]
        kinds=json.loads(row['sectors'])
        key=kinds[0] if len(kinds)==1 else 'multiple' if kinds else 'none'
        seen[x['world'][0],key,int(row['level'])].append(x)
    returns=[]
    for (a,sector,n),p in sorted(seen.items()):
        returns.append(dict(arm=a,sector=sector,level=n,count=len(p),load=avg(p,'load'),invested=round(avg(p,'investment')/100,5),
            capital=round(avg(p,'comparableCapital')/100,5),before=round(avg(p,'beforeInvestment')/100,5),after=round(avg(p,'afterInvestment')/100,5),
            perMinute=avg(p,'operatingPerMinute'),afterPerMinute=avg(p,'cashPerMinute'),maxMinute=max(value(x,'operatingPerMinute') for x in p),
            positive=sum(int(x['afterInvestment'])>0 for x in p),at7x=sum(int(x['beforeInvestment'])>=700000 for x in p)))
    assert sum(x['count'] for x in returns)==10*len(short)
    write(dest/'returns.csv',returns)
    s+='### Отрасли и уровни предприятий\n\n'
    s+='Число до черты даёт средний операционный поток владельца за минуту мира. После черты указан поток после вложений. Группировка по единственному заводу на конец интервала. При росте уровня в течение игры в результат попадает и ранний период. Прочерк означает отсутствие наблюдений. В правой колонке приведён диапазон расчётной маржи за минуту одной полностью загруженной линии T100 в базовых ценах до доставки, вложений и риска непродажи.\n\n'
    costs=get('recipe_cost')
    def owner(a,k,n):
        group=next((x for x in returns if (x['arm'],x['sector'],x['level'])==(a,k,n)),None)
        return '—' if not group else show(group['perMinute'])+' / '+show(group['afterPerMinute'])
    def limits(k,n):
        x=[value(x,'perMinute') for x in costs if x['arm']=='C' and x['sector']==k and int(x['level'])==n]
        return show(min(x),1)+'…'+show(max(x),1)
    sel=[a for a in 'ACEHI' if a in byarm]
    s+=tab(['Отрасль','Уровень',*sel,'Расчёт T100'],[[label,n]+[owner(a,k,n) for a in sel]+[limits(k,n)]
        for k,label in SECTORS.items() for n in range(1,6)])+'\n'
    s+='[Доходность всех групп](data/returns.csv) включает размеры выборок, смешанный бизнес и владельцев без завода, если такие есть. [Расчёт 110 рецептов](data/recipe_cost.csv) покрывает все доступные сочетания уровня, технологии, длительности и оплаты.\n\n'
    s+='### Непрерывные миры C\n\n'
    s+='Каждый интервал отдельный. Остаток казны дан на конец. Последняя строка мира 50 000 короче.\n\n'
    fields='npc internal exports b2b operating after treasury recurring coverage local load'.split()
    periods=get('periods')
    long=[r for r in periods if r['world'] not in short]
    s+=tab(['Seed','Конец','Длина','NPC','Внутри','Экспорт','B2B','Опер.','После','Казна','Регул.','Корзина %','Местное %','Загрузка %','Выпуск','Оптовые оплаты¹'],
        [[r['world'].split('-')[1],r['end'],r['span']]+[show(r[k]) for k in fields]+[r['units'],r['firstPaid']] for r in long])+'\n'
    s+='¹ Число договоров с первой успешной оплатой в этом интервале. [Детализация по стадиям и вложениям](data/periods.csv) · [Накопленные результаты отдельных владельцев](data/owner_periods.csv).\n\n'
    if strict:(dest.parent/'TABLES.md').write_text(s.rstrip()+'\n')
    else:(dest/'preview.md').write_text(s)
if __name__=='__main__':report(*map(Path,sys.argv[1:]))
