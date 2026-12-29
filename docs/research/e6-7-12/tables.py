"""Сравнительные таблицы из сверенных CSV. Все вычисления выполняются после завершения игр."""
from collections import Counter
import csv
import json
from pathlib import Path
from statistics import mean, median
import sys
from evidence import DATA

def num(x,prec=2):
    if x is None or x=='':return '—'
    return f'{float(x):,.{prec}f}'.replace(',',' ').replace('.',',')

def main(data=DATA):
    def read(name):
        with (data/(name+'.csv')).open(encoding='utf-8') as f:
            return list(csv.DictReader(f))
    out=['# Сводные таблицы','',
         'R — историческая 1.14, A — 1.15 с V9, E — 1.15 с V9E, P — подготовленный старт с V9E. '
         'Суффикс — горизонт в тиках. Номинальные деньги в монетах. В последнем продолжении учитывается вся экономика от тика 0. '
         'Затраты вычислителя относятся только к измеренной части. [Определения](ECONOMY.md) и [условия](BASELINE.md).','']
    def section(s):
        out.extend(['## '+s,''])
    def table(headers,body):
        out.append('| '+' | '.join(headers)+' |')
        out.append('|---|'+'---:|'*(len(headers)-1))
        for row in body:
            assert len(row)==len(headers),row
            out.append('| '+' | '.join(map(str,row))+' |')
        out.append('')
    def note(s):out.extend([s,''])
    means={r['group']:r for r in read('means')}
    groups=[k for k in ('R6000','A6000','E6000','P6000','E24000','P24000','E50000','L6000') if k in means]
    worlds=read('worlds')
    keys={g:{x['world'] for x in worlds if x['arm']+x['ticks']==g and x['map']=='long_tract_v3' and x['mode']=='fast'} for g in groups}
    def values(cols,base=means,prec=2):
        return [[g]+[num(base[g][k],prec) for k in cols.split()] for g in groups]
    def selected(table,g):return [r for r in table if r['world'] in keys[g]]
    section('Масштаб и структура')
    note('Среднее за весь горизонт. Проценты усредняются по мирам. Последний столбец — отношение средних сумм внутреннего оборота и экспорта.')
    table(['Группа','Миров','Оборот','Фикс. цены','Внутри','Экспорт','B2B','Внутри, %','B2B, %','Внутри / экспорт, %'],
         [[g,means[g]['count'],*row[1:],num(100*float(means[g]['internal'])/float(means[g]['exports']))]
          for g,row in zip(groups,values('npc fixed internal exports b2b domesticShare b2bShare'))])
    channels=read('channels')
    titles=['Жителям','Учреждениям','B2B','Экспорт обычный','Экспорт технологический','Экспорт весь','Внутренний оборот','Весь оборот NPC','Импорт жителей','Импорт учреждений','Импорт владельцев']
    for group in (groups[:4],groups[4:]):
        if not group:continue
        buckets={g:[r for r in channels if r['group']==g] for g in group}
        note('В ячейке монеты и физические единицы. Строки итогов пересекаются со своими составляющими.')
        table(['Канал',*group],[[title,*[num(buckets[g][i]['coins'])+' / '+num(buckets[g][i]['units']) for g in group]]
                                for i,title in enumerate(titles)])
    table(['Группа','Продавцов B2B','Покупателей','Пар','Повторов','Ведущая пара, %','Продано видов товаров¹'],
          values('sellers buyers pairs repeat top sku'))
    note('¹ Число различных товаров во всех оплаченных каналах NPC, без импорта. Статистика связей — среднее на один мир.')
    section('Результат потребления')
    table(['Группа','Население','FTE','Частные места','Без работы','Покрыто, %','Местное, %','Нет денег, шт.','Нет товара, шт.','Ожидают, шт.'],
          values('residentsEnd employment private unemployed coverage local noMoney noStock pending'))
    table(['Группа','Чистый доход','Регулярные покупки','Крупные покупки','Остаток кошелька','Сбережения'],
          values('net regular durables wallet savings'))
    consumed=read('consumption')
    for basket,title in [('regular','Регулярная корзина'),('durable','Крупные покупки')]:
        note(title+'. Средние количества в главных сериях в порядке «местные / импорт / спрос».')
        subset=[r for r in consumed if r['basket']==basket]
        def counts(g,item):
            rows=[r for r in selected(subset,g) if r['item']==item]
            if not rows:return '—'
            return ' / '.join(num(sum(int(r[k]) for r in rows)/len(keys[g]),1) for k in ('localUnits','importUnits','demand'))
        table(['Товар',*groups[:4]],[[item,*[counts(g,item) for g in groups[:4]]] for item in sorted({r['item'] for r in subset})])
    section('Источники средств и казна')
    table(['Группа','Внешний вход','Внешний выход','Гранты владельцам','Компенсации','Казна в конце','Изменение','Регулярное сальдо','Мин. доступно¹'],
          values('externalIn externalOut cashGrants grant treasury delta recurring minAvailable'))
    note('¹ Среднее из минимумов доступной казны по снимкам каждого мира. Обороты внешнего счёта включают возвраты неиспользованных бюджетов. Это валовые проводки.')
    section('Денежный результат владельцев')
    table(['Группа','До инвестиций','Инвестиции','После инвестиций','Начальный капитал','Рост капитала','Поток / старт, %'],
          values('beforeInvestment investment afterInvestment initialCapital capitalDelta cashReturn'))
    names=dict(zip('dairy materials metallurgy machinery woodworking chemical food electronics'.split(),
                   ['Молочная','Стройматериалы','Металлургия','Машиностроение','Деревообработка','Химия','Пищевая','Электроника']))
    industries=read('industries')
    note('Суммарные строки выше относятся ко всем владельцам одного города. Далее — доходность на владельца по стартовому направлению. '
         'До и после инвестиций указаны монеты за минуту мира. Лично — результат после инвестиций за минуту занятости. '
         'N — число владельцев с повторениями по seed. Минус и пустая касса — количество наблюдений в конце.')
    for g in groups:
        if g=='L6000':continue
        note('**'+g+'**')
        table(['Отрасль','N','До','После','Лично','Загрузка, %','Без сырья, %','Поток / старт, %','Рост капитала','Минус','Пустая касса'],
             [[names[r['sector']],r['count'],*[num(r[k]) for k in 'operating after personal working noInputs returnPct capitalGrowth'.split()],
                r['negativeAfter'],r['broke']] for r in industries if r['group']==g])
    recoveries=read('recovery')
    machines=read('machines')
    labor=read('labor')
    def owner_metrics(g):
        rows=selected(recoveries,g)
        bought=[r for r in rows if int(r['capex'])]
        settled=[int(r['nonnegativeFrom']) for r in bought if r['nonnegativeFrom']]
        units=selected(machines,g)
        work=selected(labor,g)
        n=len(keys[g])
        return [g,len(bought),len(settled),num(median(settled),0) if settled else '—',len(units),
                sum(1 for r in units if r['unrecoveredAtBase']=='0'),
                *[num(sum(int(r[k]) for r in work)/n,1) for k in ('manualUnits','machineUnits','ownerTravelTicks','ownerIdleTicks')]]
    table(['Группа','Инвесторов','Вернули затраты¹','Медиана тика¹','Установок','Покрыли цену²','Вручную, шт.','Машиной, шт.','Путь, тики','Свободно, тики'],
          [owner_metrics(g) for g in groups])
    note('¹ Владелец с инвестициями и неотрицательным денежным результатом после последнего вложения к концу игры. Медиана по достигшим этого состояния. '
         '² Стоимость выпуска по базе за вычетом зарплаты группы достигла цены установки. Это оценка до логистики и реализации. '
         'Первые пять показателей — по выборке, последние четыре — в среднем за мир.')
    section('Самостоятельные действия')
    actions={r['group']:r for r in read('actions')}
    note('Суммы по мирам, без отдельных тестов. Подписанный договор не является выдачей. Подробные определения в [NPC](NPC.md).')
    metrics={'published':'Положительные публикации спроса','WholesaleOffered':'Предложения опта','WholesaleAccepted':'Подписания',
        'WholesaleSale':'Оплаченные отборы опта','ShopPurchase':'Покупки в лавках','GoodsCollected':'Выдачи из лавок',
        'pickup':'Все отборы самовывозом','truckBuys':'Погрузки закупок грузовиком','combined':'Совмещённые поездки владельцев',
        'backhauls':'Обратный груз владельца','multiLoad':'Рейсы с разными загрузками','repeatBuying':'Назначения повторной закупки',
        'repeatCycles':'Повторные грузовые циклы','ShelfReplenished':'Автопополнения полок','GoodsPacked':'Упаковка',
        'timelyIssues':'Списание до долга','MaintenanceDue':'Наступления долга','InstitutionPurchase':'Покупки учреждений',
        'KitAccepted':'Вступления в комплект','KitDeposited':'Сдачи компонентов','contractsEnded':'Закрытые окна комплектов',
        'kits':'Оплаченные комплекты','joint':'В т. ч. совместные','MunicipalShiftCompleted':'Смены подряда',
        'transfers':'Циклы добывающих установок','second':'Владельцы второго предприятия','returns':'Развороты с грузом',
        'limited':'Пересмотры маршрутов','noPath':'Отказы NoPath'}
    table(['Событие',*groups],[[label,*[actions[g][key] for g in groups]] for key,label in metrics.items()])
    transport=read('haul')
    def distances(g):
        rows=selected(transport,g)
        by=Counter()
        for r in rows:by[r['metric']]+=float(r['value'])
        amount=len(keys[g])
        return [g,num(means[g]['departLoaded'],1),num(means[g]['departEmpty'],1),
                *[num(by[k]/amount,1) for k in ('truck.distance','truck.empty','distance','empty','legs','loadedLegs')]]
    table(['Группа','С грузом','Пустые','Путь машин','Пустой путь','Путь владельцев','Пустой путь','Участки','С грузом'],
          [distances(g) for g in groups])
    note('Средние по миру. Первые две колонки — отправления машин. Расстояния в единицах счётчиков Runner. Последние две колонки — участки движения владельцев.')
    section('Динамика внутри одного мира')
    note('Накопленные результаты с начала мира. Последнее окно 50-тысячной проверки короче остальных. '
         'Ранние окна разных горизонтов с одинаковым seed не считаются дополнительными мирами. '
         '[По владельцам](data/trajectory_owners.csv).')
    table(['Мир','Тик','Оборот','Внутри','B2B','Внутри, %','Покрытие, %','Местное, %','Казна','После вложений'],
          [[r['world'],r['tick'],*[num(r[k]) for k in 'npc internal b2b share coverage local treasury after'.split()]]
           for r in read('trajectory')])
    section('Стоимость вычисления')
    table(['Группа','С тика','Время, с','CPU, с','Пик RSS, МиБ','Тиков/с','Сохранения, с','Симуляция, с'],
          values('startTick seconds cpu rssMiB tps checkpoints simulation'))
    note('Среднее по сериям. Машина была разделена между несколькими заданиями. Для чистого измерения быстродействия нужен отдельный стенд.')
    (data.parent/'TABLES.md').write_text('\n'.join(out).rstrip()+'\n',encoding='utf-8')

if __name__=='__main__':main(*map(Path,sys.argv[1:]))
