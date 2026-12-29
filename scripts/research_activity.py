"""Динамика E6.9 по одному проходу журнала. Владельцам других заводов данные не передаются."""
from collections import Counter, defaultdict


def ident(value):
    return value.get('value') if isinstance(value,dict) else value


class Activity:
    def __init__(self,scenario,state):
        self.end=state['tick']
        self.state=state
        self.types={i['id']:{p['itemId'] for p in i['products']}
                    for i in scenario['economy']['development']['industries']}
        self.plants={b['id']:(b['ownerId'],b['typeId'],b.get('level',1))
                     for b in scenario.get('buildings') or [] if b['typeId'] in self.types}
        self.shops={str(ident(b['id'])):ident(b['ownerId']) for b in state.get('buildings',[])}
        self.lines={ident(w['id']):ident(p['id']) for p in state['enterprises'] for w in p.get('workshops',[])}
        self.batches={}
        self.rows=[]
        self.paid_products=set()
        self.made_products=set()
        self.reached=set()
        self.paid_xp=0
        self.refitted=set()
        self.first=1
        self.clear()

    def clear(self):
        self.output=set()
        self.sold=set()
        self.local=set()
        self.running=set()
        self.pairs=set()
        self.count=Counter()

    def observe(self,e):
        tick=e['tick']
        while tick>=self.first+1000:
            self.close(self.first+999)
        kind=e['type']
        actor=ident(e.get('actorId'))
        entity=e.get('entityId')
        item=e.get('itemId')
        reason=e.get('reasonCode','')
        if kind=='IndustryExperienceEarned' and reason=='Paid':
            self.paid_xp+=e['quantity']
        if kind=='WorkshopModernizationCompleted':
            self.refitted.add(actor)
        if kind=='BuildingConstructed' and reason in self.types:
            self.plants[entity]=(actor,reason,1)
            self.count['opened']+=1
        elif kind=='BuildingDemolished':
            self.plants.pop(entity,None)
        elif kind=='BuildingUpgraded' and entity in self.plants:
            owner,sector,level=self.plants[entity]
            self.plants[entity]=(owner,sector,level+1)
            self.count['upgrades']+=1
        elif kind=='WorkshopBatchStarted' and str(reason).isdigit():
            line=int(reason)
            self.batches[entity]=self.lines.get(line,line)
        elif kind=='ProductionCompleted':
            self.output.add(item)
            self.made_products.add(item)
            p=self.batches.pop(entity,None)
            if p is not None:
                self.running.add(p)
        elif kind in ('ShelfSale','WholesaleSale','CapitalSaleSettled','KitSale'):
            self.sold.add((actor,item))
            self.paid_products.add(item)
            if kind in ('ShelfSale','WholesaleSale'):
                self.local.add(item)
            if kind=='WholesaleSale':
                self.pairs.add((actor,int(reason)))
        elif kind=='ShopPurchase' and reason in self.shops:
            self.pairs.add((self.shops[reason],actor))
        if kind in ('WorkshopModernizationCompleted','LogisticsTripCompleted','WholesaleSale',
                    'WholesaleExpired','VehicleAssigned','LogisticsPurchased','EnterprisePolicySet'):
            self.count[kind]+=1
        if kind=='RegionalGrant':
            self.count['region']+=e['amountMinor']

    def close(self,end):
        owners=Counter(a for a,s,l in self.plants.values())
        levels=Counter(l for a,s,l in self.plants.values())
        self.reached.update(a for a,s,l in self.plants.values() if l>=3)
        sectors={(a,s) for a,s,l in self.plants.values()}
        cold=sum(not any((a,item) in self.sold for item in self.types[s]) for a,s,l in self.plants.values())
        self.rows.append(dict(start=self.first,end=end,plants=len(self.plants),
            active=len(self.running.intersection(self.plants)),multi=sum(n>=2 for n in owners.values()),
            extra=len(sectors)-len(owners),opened=self.count['opened'],levels=dict(sorted(levels.items())),
            reached=len(self.reached),refitted=len(self.refitted),xp=self.paid_xp,
            madeTotal=len(self.made_products),paidTotal=len(self.made_products & self.paid_products),
            upgraded=self.count['upgrades'],modernized=self.count['WorkshopModernizationCompleted'],
            produced=len(self.output),local=len(self.local),links=len(self.pairs),noSale=cold,
            hires=self.count['LogisticsPurchased'],assigned=self.count['VehicleAssigned'],
            trips=self.count['LogisticsTripCompleted'],wholesale=self.count['WholesaleSale'],
            expired=self.count['WholesaleExpired'],policies=self.count['EnterprisePolicySet'],
            regionalMinor=self.count['region']))
        self.first=end+1
        self.clear()

    def result(self):
        while self.first<=self.end:
            self.close(min(self.end,self.first+999))
        def carriers(trucks):
            lines=[l for l in self.state['logistics'] if bool(l.get('vehicleId'))==trucks]
            return dict(assigned=len(lines),used=sum(l['completedTrips']>0 for l in lines),
                        trips=sum(l['completedTrips'] for l in lines),moving=sum(bool(l.get('trip')) for l in lines))
        return dict(windows=self.rows,foot=carriers(False),motor=carriers(True))


def tables(data):
    if not data:
        return []
    def section(title,headers,keys,note):
        rows=[[r[k] if k!='levels' else ', '.join(f'{l} × {n}' for l,n in r[k].items()) or '—'
               for k in keys.split()] for r in data['windows']]
        return dict(title=title,note=note,headers=headers.split('|'),rows=rows)
    growth=all('madeTotal' in r for r in data['windows'])
    return [section('Промышленное развитие и ассортимент',
        'С тика|До|Заводы|С выпуском|Открыто|Уровень × число|Улучшения|Модернизации|Владельцы 2+|Доп. отрасли'+
        ('|Владельцы III+|С новой оснасткой|Опыт за продажи|Выпущено видов|Из них с продажами' if growth else ''),
        'start end plants active opened levels upgraded modernized multi extra'+
        (' reached refitted xp madeTotal paidTotal' if growth else ''),
        'Окна до 1000 тиков. С выпуском означает хотя бы одну законченную партию за окно в сохранившемся к его концу здании. Последние пять столбцов промышленной прогрессии накапливаются с начала партии.'),
        section('Живая экономика · сбыт и снабжение',
        'До|Выпуск, видов|Местных продаж, видов|Связи|Без продаж*|Новых мест|Назначено машин|Рейсы|Опт|Истекло|Грант, сотых',
        'end produced local links noSale hires assigned trips wholesale expired regionalMinor',
        'Связи по оплате в лавке и опте. *Нет продаж подходящего товара владельцем за окно. При нескольких производителях одного товара это нижняя оценка.'),
        dict(title='Использование транспорта',headers=['Вид','Назначено','С рейсами','Завершено рейсов','В пути'],
             rows=[[name,*[data[key][k] for k in ('assigned','used','trips','moving')]]
                   for name,key in [('Снабженцы','foot'),('Автомобили','motor')]],
             note='Накопленные рейсы действующих линий Freight. Отдельные маршруты с несколькими остановками сюда не входят.')]
