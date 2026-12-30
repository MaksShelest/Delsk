"""Итоговые таблицы только для полных заранее выбранных пар E6.18.1."""
from decimal import Decimal as D
from compare import compare, read_table
from check import HERE, DATA, read
from measure import dump

METRICS = {
    'paid':'Выручка за товар', 'sold':'Продано единиц', 'internal':'Внутренний оборот',
    'internalUnits':'Внутренние единицы', 'b2b':'Между владельцами', 'units':'Единиц между владельцами',
    'pairs':'Направленных связей', 'repeat':'Из них с повтором', 'resident':'Жителям, монеты',
    'municipal':'Городу, монеты', 'imports':'Импорт всех, монеты', 'imported':'Импорт, единицы',
    'business':'Импорт владельцев, монеты', 'importShare':'Привозных во внутренних покупках',
    'export':'Обычный экспорт', 'tech':'Комплекты', 'exportShare':'Доля внешней выручки',
    'op':'Операционный доход', 'capex':'Вложения', 'net':'После вложений', 'median':'Медиана владельца',
    'perMinute':'На владельца за минуту', 'top3':'Доля трёх по доходу', 'positive':'В плюсе до вложений',
    'output':'Выпуск', 'outputPerLine':'На линию за 10 тыс.', 'load':'Загрузка',
    'enabledLoad':'На включённых линиях', 'openLoad':'При открытой заявке',
    'starvedShare':'Нехватка входа', 'pausedShare':'Пауза владельца',
    'travel':'В дороге', 'idle':'Свободное время', 'trips':'Поездки', 'freight':'Логистика, монеты',
    'coverage':'Покрытие потребностей', 'local':'Местные обычные покупки',
    'otherLocal':'Из них без хлеба', 'nf_local':'Из них непродовольственные',
    'regularTypes':'Видов обычных местных товаров', 'durable':'Местные долговечные',
    'durableImport':'Привозные долговечные', 'savings':'Накопления жителей',
    'localPerResident':'Местных на жителя за 10 тыс.', 'pop':'Жителей в конце', 'treasury':'Казна в конце'
}
SHARES='importShare exportShare top3 load enabledLoad openLoad starvedShare pausedShare travel idle coverage paidLoad'.split()
HEADLINE='paid sold internalUnits units imports tech op net median load travel local nf_local durable'.split()
LATE='paid sold internal units pairs imports export tech op net perMinute load starvedShare travel coverage local nf_local durable treasury'.split()
LONG=('long42','trade42','cityLong42')
NAMES={'long42':'Контроль','trade42':'Trade','cityLong42':'City','speed30':'Скорость'}
MATURE={'paid':'Выручка', 'sold':'Продано', 'internal':'Внутри', 'b2bUnits':'Между владельцами, ед.',
        'pairs':'Связи','imports':'Импорт','export':'Экспорт','tech':'Комплекты','op':'Доход',
        'net':'После вложений','perMinute':'На владельца в минуту','load':'Загрузка','travel':'В дороге',
        'ownerCash':'Деньги владельцев','treasury':'Казна'}


def value(x,digits=2):
    text=f'{x:,.{digits}f}'.replace(',',' ').replace('.',',')
    return text.rstrip('0').rstrip(',') if digits else text


def change(field,base,x):
    unit='%' if field in SHARES else ''
    result=value(x,4 if field=='perMinute' else 3 if unit else 2)+unit
    if base is None:
        return result
    delta=x-base
    fmt=lambda n:('+' if n>0 else '')+value(n,3 if unit else 2)
    if unit:
        return result+' ('+fmt(delta)+' п. п.)'
    if not base:
        return result+' (—)'
    return result+' ('+fmt(100*delta/abs(base))+'%)'


def write_table(out,title,labels,records,fields,metric=METRICS):
    out.extend(['',f'### {title}','','| Показатель | '+' | '.join(labels)+' |','|---|'+'---:|'*len(records)])
    for field in fields:
        cells=[change(field,records[0][field] if i else None,row[field]) for i,row in enumerate(records)]
        out.append('| '+metric[field]+' | '+' | '.join(cells)+' |')


def main():
    if not __debug__:
        raise RuntimeError('Нужны проверки сопоставимости, запустите без -O')
    worlds={r['world']:r for r in read('runs')}
    groups={r['world']:int(r['owners']) for r in read('windows')}
    get=read_table()
    rows=[]
    out=['# Сопоставимые отрезки E6.18.1','',
         'В скобках указано изменение к первой числовой колонке каждой таблицы. Для долей приведены процентные пункты. При нулевой базе процент не определён. В [CSV](data/comparison.csv) есть также абсолютные разности и относительные изменения долей. Отрезки исключают левую границу и включают правую. Подробные определения даны в [отчёте](E6-18.1.md).','',
         'Во всех таблицах V18. Контроль — 1.21 и скорость 1. «Скорость» — только ×1,2. В Trade движение также ускорено, на текущие покупки идёт 70% нового заработка вместо 65%. City дополнительно меняет длительность, смену и обслуживание. На 42 показан один и тот же старт в разных интервалах. Ранние окна длинных миров не считаются дополнительными повторами.']
    def period(title,names,start,end,fields,labels=None):
        assert len({worlds[n]['seed'] for n in names})==len({groups[n] for n in names})==1
        records=[get(n,start,end) for n in names]
        rows.extend(compare(get,names[0],names[1:],start,end))
        write_table(out,title,labels or [NAMES[n] for n in names],records,fields)
    out.extend(['','## Отбор на 42'])
    for end in (10000,20000,30000,90000):
        names=(LONG[0],'speed30',*LONG[1:]) if end<=30000 else LONG
        period(f'От старта до {value(end)}',names,0,end,METRICS)
    out.extend(['','## Последние общие полные интервалы на 42'])
    for end in (70000,80000,90000):
        period(f'{value(end-10000)}–{value(end)}',LONG,end-10000,end,LATE)
    out.extend(['','Контроль окончен на 92 тысячах. Далее база сравнения временно меняется на Trade.'])
    period('90 000–100 000, только два новых режима',LONG[1:],90000,100000,LATE)
    out.extend(['','## Развитие на общей дате','',
                'Загрузка под оплаченный выпуск оценивается по времени выпуска уже оплаченных партий. Метод и оговорки приведены в [разборе вложений](INVESTMENTS.md). Число улучшений указано с начала мира.'])
    extra={'plants':'Производственных зданий','upgrades':'Повышений уровня','modern':'Модернизаций',
           'level5':'Зданий уровня V','made':'Выпуск','credited':'Оплаченный выпуск по учёту партий',
           'load':'Загрузка','paidLoad':'Загрузка под оплаченный выпуск','pay':'Зарплата производственных работников',
           'energy':'Энергия','capex':'Вложения'}
    prefixes={(r['world'],int(r['end'])):r for r in read('seen-prefixes',HERE/'model')}
    for end in (20000,30000,90000):
        block=[{k:D(prefixes[n,end][k]) for k in extra} for n in LONG]
        for n,r in zip(LONG,block):
            base=get(n,0,end)
            assert base['output']==r['made'] and base['capex']==r['capex']
            assert abs(base['load']-r['load'])<=D('0.001')
        write_table(out,'На '+value(end),[NAMES[n] for n in LONG],block,extra,extra)
    out.extend(['','## После прекращения роста на 42','',
                'Одинаковая длина до и после для каждого города. Тысяча с первым достижением 440 исключена, если граница попала внутрь неё. Денежные остатки и казна — на конец окна. [Полная таблица](data/maturity.csv) содержит и последние 20 тысяч каждого запуска. В контроле первые и последние 20 полных тысяч после предела совпадают. В новых профилях они частично пересекаются. Это повторное рассмотрение тех же партий.'])
    maturity={(r['world'],r['phase']):r for r in read('maturity')}
    for n in LONG:
        before,after=(maturity[n,phase] for phase in ('before','after'))
        assert int(after['end'])-int(after['start'])==int(before['end'])-int(before['start'])
        assert int(before['end'])<=int(before['firstCap'])<=int(after['start'])
        records=[{f:D(r[f]) for f in MATURE} for r in (before,after)]
        labels=[r['start']+'–'+r['end'] for r in (before,after)]
        write_table(out,NAMES[n]+', первые 440 на '+before['firstCap'],labels,records,MATURE,MATURE)
    for phase,label in [('after','Первые 20 тысяч после предела'),('last','Последние 20 тысяч каждого запуска')]:
        selected=[maturity[n,phase] for n in LONG]
        assert all(int(r['end'])-int(r['start'])==20000 and int(r['low'])==440 for r in selected)
        records=[{f:D(r[f]) for f in MATURE} for r in selected]
        labels=[NAMES[n]+' '+r['start']+'–'+r['end'] for n,r in zip(LONG,selected)]
        write_table(out,label,labels,records,MATURE,MATURE)
    for seeds,end,label in [((100,101),20000,'Остальные старты отбора'),
                            ((713,3109,2027),10000,'Независимая короткая проверка')]:
        out.extend(['','## '+label])
        for seed in seeds:
            names=[k+str(seed) for k in ('base','speed','trade','city')]
            period(f"Seed {seed}, владельцев {groups[names[0]]}, {value(end)} тиков",names,0,end,HEADLINE,
                   ['Контроль','Скорость','Trade','City'])
    dump(DATA/'comparison.csv',rows)
    (HERE/'TABLES.md').write_text('\n'.join(out)+'\n',encoding='utf-8')
    print(len(rows),'сопоставленных величин')


if __name__=='__main__':
    main()
