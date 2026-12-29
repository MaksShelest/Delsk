"""Дополнение экономического ZIP. Оплаченные операции читаются из единственного прохода ledger."""
from collections import Counter, defaultdict
import json

from research_business_export import PortfolioExport
from research_diary import ACTIONS, INVEST, REASONS, coins, describe

CAPEX = set('PlotPurchase ParcelPurchase Construction BuildingUpgrade WorkshopOutfit WorkshopModernization '
            'VehiclePurchase EquipmentPurchase EquipmentUpgrade LogisticsPurchase LogisticsUpgrade VehicleHandlingKit '
            'LoadingPlatformUpgrade HandcartPurchase ResourcePurchase RoadConstruction'.split())
GRANTS = {'ProvincialParcelGrant','ProvincialConstructionGrant','ProvincialOperatingReserve'}
SALES = set('WholesalePayment ShopPurchase ResidentPurchase DurablePurchase MunicipalFood CapitalSettlement '
            'PickupPayment DeliveryPayment ProvincialOutputPurchase InstitutionPurchase KitPayment KitSale'.split())


def gaps(actor, kind, ticks, end):
    prev = 0
    for tick in sorted(ticks | {end+1}):
        if tick-prev > 600:
            yield dict(actor=actor, kind=kind, firstTick=prev+1, lastTick=tick-1, ticks=tick-prev-1,
                       reason='NoEntryObserved')
        prev = tick


class Evidence:
    def __init__(self):
        self.portfolio = PortfolioExport()
        self.actors = {}
        self.production = defaultdict(set)
        self.sales = defaultdict(set)
        self.financial = defaultdict(set)
        self.operating = defaultdict(Counter)
        self.invest = []
        self.moves = []
        self.purchases = defaultdict(list)
        self.completions = {}
        self.realized = defaultdict(list)

    def event(self, row, actor):
        self.portfolio.event(row, actor)
        kind = row.get('type')
        if kind == 'ProductionCompleted':
            self.production[actor].add(row['tick'])
        elif kind in ('StorageConstructionStarted','WorkshopModernizationStarted','WorkshopOutfitStarted',
                      'BuildingConstructed','BuildingUpgraded','WorkshopModernizationCompleted','WorkshopOutfitted',
                      'ParcelPurchased','EquipmentPurchased','EquipmentUpgraded','LogisticsPurchased','LogisticsUpgraded',
                      'ResourcePurchased','HandcartPurchased','VehiclePurchased','PlotPurchased'):
            command = row.get('commandId')
            if row.get('amountMinor'):
                self.purchases[actor,row['tick'],row['amountMinor']].append((command,kind,row['entityId']))
            if command and not kind.endswith('Started'):
                self.completions[actor,command]=(row['tick'],kind,row['entityId'])
        elif kind == 'ShelfSale' and row.get('quantity',0)>0:
            self.realized[actor,row['itemId']].append((row['tick'],row['quantity'],row['amountMinor']))
        elif kind in ('MovementBlocked','MovementRecovered','RouteReview','RouteTurnedBack','RouteCancelled'):
            self.moves.append(dict(actor=actor,tick=row['tick'],reason=row.get('reasonCode'),type=kind,
                                   entity=row.get('entityId'),command=row.get('commandId')))

    def ledger(self, row):
        self.portfolio.audit.payment(row,self.actors)
        t = row['tick']
        amount = row['amountMinor']
        if not amount:
            return
        code = row['reason'].split(':')[0]
        for field,sign in (('creditAccount',1),('debitAccount',-1)):
            a = self.actors.get(row[field]['value'])
            if a is None:
                continue
            self.financial[a].add(t)
            if code in GRANTS:
                continue
            if sign < 0 and code in CAPEX:
                self.invest.append((a,t,code,amount))
            else:
                self.operating[a][t] += sign*amount
            if sign > 0 and code in SALES:
                self.sales[a].add(t)


def rows(s):
    # Незакрытые серии пересекаются с опубликованными при смене тика.
    pending = {r['id']:r for r in s.rows('decision-journal.open.jsonl')}
    for r in s.rows('decision-journal.jsonl'):
        pending.pop(r['id'],None)
        yield r
    yield from pending.values()


def report(s, z, table, diagnostic, config):
    evidence = s.diary
    seen = defaultdict(Counter)
    selected, obstacles, refusals = (defaultdict(Counter) for _ in range(3))
    episodes, entries, examples = [], {}, {}
    decisions, work, quotes = {}, {}, []
    name = 'decision-journal.jsonl'
    active = s.prefix+name in s.files
    if active:
        with z.open(name,'w',force_zip64=True) as dest:
            for r in rows(s):
                if hasattr(s,"pickup"): s.pickup.decision(r)
                evidence.portfolio.decision(r)
                d = r['data']
                a, n, t = r['actor'], r['repeats'], r['firstTick']
                category, status, action, reason = d['category'], d['status'], d['action'], d['reason']
                dest.write(json.dumps(r,ensure_ascii=False,separators=(',',':'),allow_nan=False).encode()+b'\n')
                seen[a]['rows'] += 1
                seen[a][status] += n
                if status=='selected':
                    selected[a][action] += n
                    if action in INVEST or (d.get('details') or {}).get('investmentId'):
                        seen[a]['investments'] += n
                        decisions[a,r['id']] = t
                        for command in (d.get('details') or {}).get('commands',[]):
                            work[a,command] = r['id']
                if status=='matched' and action in ('Trial','StockShelf') and d.get('priceMinor'):
                    quotes.append((a,t,r['id'],d.get('item'),d['priceMinor'],r['lastTick'],n))
                if status in ('declined','excluded'):
                    refusals[a][reason] += n
                    if a not in examples or examples[a]['repeats']<n:
                        examples[a]=r
                if status=='failed' or category=='downtime':
                    obstacles[a][reason] += n
                if category=='downtime':
                    episodes.append(dict(actor=a,kind='Workshop',firstTick=t,lastTick=r['lastTick'],ticks=n,reason=reason,
                                         plant=d.get('plant'),workshop=d.get('workshop'),recipe=d.get('recipe')))
                    seen[a]['longest']=max(seen[a]['longest'],n)
                    continue
                if d.get('command') and d.get('link')=='command' and d.get('related'):
                    work[a,d['command']]=d['related']
                key=(a,category,action,d.get('item'),d.get('plant'),d.get('workshop'),d.get('recipe'),status,reason)
                ix=entries.setdefault(key,[t,t,0,0])
                ix[:]=min(ix[0],t),max(ix[1],r['lastTick']),ix[2]+1,ix[3]+n
    table('decision-journal',(dict(zip(('actor','category','action','item','plant','workshop','recipe','status','reason',
          'firstTick','lastTick','series','evaluations'),k+tuple(v))) for k,v in sorted(entries.items(),key=lambda i:i[1][0])),
          'actor category action item plant workshop recipe status reason firstTick lastTick series evaluations'.split())
    table('movement-recovery',evidence.moves,'tick actor type entity reason command'.split())
    evidence.portfolio.output(table, diagnostic or {}, config, s.read("final-state.json") or {},
                              s.read("fleet.json") or {})
    actors = (set(evidence.actors.values()) | set(seen)) - {0}
    end = s.tick or 0
    windows=(diagnostic.get('industrial') or {}).get('windows') or []
    table('decision-outcomes',decision_outcomes(evidence,end),
          'id actor goal item through observedUntil complete operatingMinor salesTicks productionTicks'.split())
    summary = []
    lines = ['# Дневник решений', '', f'Граница наблюдения t{end}. Подробные события в decision-journal.jsonl.',
             'Числа отказов учитывают повторы. Код отказа отличается от срыва выполнения.',
             'Отсутствие записей не доказывает отсутствия деятельности. Суммы в CSV даны в сотых монеты.',
             'Интервалы без проводок или выпуска показаны от 600 тиков. Простой цеха определяется по продвижению работы.',
             'Операционный поток исключает стартовые гранты и капитальные затраты. Точная чистая прибыль неизвестна.', '']
    if not active:
        lines.append('Подробный журнал в этой попытке отсутствует.')
    for a in sorted(actors):
        counts=seen[a]
        longest=0
        if a in evidence.actors.values():
            for kind, ticks in (('Finance',evidence.financial[a]),('Output',evidence.production[a])):
                intervals=list(gaps(a,kind,ticks,end))
                episodes.extend(intervals)
                if kind=='Finance':
                    longest=max((r['ticks'] for r in intervals),default=0)
        flow=evidence.operating[a]
        f = sum(v for t,v in flow.items() if t>max(0,end-10000))
        prev = sum(v for t,v in flow.items() if max(0,end-20000)<t<=end-10000)
        unit=[u for u in diagnostic.get('units',[]) if u.get('actor')==a and u.get('kind')=='workshop']
        summary.append(dict(actor=a,records=counts['rows'],selected=counts['selected'],focus=counts['focus'],
                 investments=counts['investments'],failed=counts['failed'],declined=counts['declined'],excluded=counts['excluded'],
                 lastFinancialTick=max(evidence.financial[a],default=None),lastProductionTick=max(evidence.production[a],default=None),
                 lastSaleTick=max(evidence.sales[a],default=None),longestWorkshopIdle=max((u.get('idle',{}).get('longest',0) for u in unit),default=counts.get('longest')),
                 longestFinancialGap600=longest if a in evidence.actors.values() else None,
                 operatingMinorLast10000=f if a in evidence.actors.values() else None,
                 operatingMinorPrevious10000=prev if a in evidence.actors.values() and end>10000 else None,
                 strategies=selected[a].most_common(8),refusals=refusals[a].most_common(8),obstacles=obstacles[a].most_common(8),
                 lines=len(unit) if diagnostic else None,states=Counter(u.get('reason') for u in unit)))
        lines += [f'## NPC №{a}', '',
                  f"Выбрано планов {counts['selected']}, включая инвестиционные {counts['investments']}. "
                  f"Отказов {counts['declined']}, срывов {counts['failed']}.",
                  'Частые планы — '+', '.join(f'{ACTIONS.get(k,k)} ({v})' for k,v in selected[a].most_common(5)) + '.'
                  if selected[a] else 'Планы не записаны.']
        if a in examples:
            example=examples[a]
            lines += ['',f"t{example['firstTick']} · "+describe(example)['text']]
        if a in evidence.actors.values():
            lines += ['',f'Операционный поток за последние {min(end,10000)} тиков — {coins(f)} мон.']
        lines.append('')
    table('decision-summary',summary or [],list(summary[0]) if summary else ['actor','records'])
    table('inactivity-episodes',sorted(episodes,key=lambda r:r['firstTick']),
          'actor kind firstTick lastTick ticks reason plant workshop recipe'.split())
    table('investment-observation',investments(evidence,windows,decisions,work,end),
          'actor paidTick reason capitalMinor action entity command decisionId decisionTick commissionedTick beforeTicks beforeMinor afterTicks afterMinor utilization observedThrough '
          'utilizationFromTick utilizationThroughTick lineTicks advancedTicks'.split())
    table('price-observation',prices(evidence,quotes),
          'actor item firstTick lastTick evaluations assessmentId offerMinor nextSaleTick waitTicks units receivedMinor realizedUnitMinor differenceMinor'.split())
    lines+=['## Проверка ожиданий', '',
            'В price-observation приведена следующая продажа того же товара с полки владельца после последней оценки серии. '
            'Сравниваются цены. Один чек может быть контекстом нескольких оценок. Суммировать такие строки нельзя.',
            'В investment-observation платёж сопоставлен по владельцу, тику и сумме с единственным событием актива. '
            'Ввод и решение сопоставляются по команде. Сравнение потока владельца охватывает до 1000 тиков до оплаты '
            'и до 1000 тиков после ввода. Загрузка предприятия приведена отдельно за первый доступный период '
            'без тиков до ввода. Границы utilizationFromTick и utilizationThroughTick включены. '
            'Доля равна advancedTicks / lineTicks. Ноль означает фактический простой, пустое поле — нет замера. '
            'Без подтверждённого ввода оценки после инвестиции нет. Причинность и чистая окупаемость не установлены.']
    z.writestr('decision-journal.md','\n'.join(lines)+'\n')


def decision_outcomes(evidence, end):
    # Наблюдается весь портфель за 1000 тиков после последнего повтора.
    # Интервалы пересекаются, поэтому суммировать эти строки нельзя.
    from bisect import bisect_right
    from itertools import accumulate
    indexed={}
    for row in evidence.portfolio.tables['decision-alternatives']:
        if not row['selected']:
            continue
        actor=row['actor']
        if actor not in indexed:
            net=evidence.operating[actor]
            ticks=sorted(net)
            indexed[actor]=(ticks,list(accumulate((net[t] for t in ticks),initial=0)),
                            sorted(evidence.sales[actor]),sorted(evidence.production[actor]))
        ticks,sums,sales,production=indexed[actor]
        start=row['through']
        stop=min(end,start+1000)
        def count(series):
            return bisect_right(series,stop)-bisect_right(series,start)
        yield dict(id=row['id'],actor=actor,goal=row['goal'],item=row.get('item'),through=start,
                   observedUntil=stop,complete=stop-start==1000,
                   operatingMinor=sums[bisect_right(ticks,stop)]-sums[bisect_right(ticks,start)],
                   salesTicks=count(sales),productionTicks=count(production))


def investments(evidence,windows,decisions,work,end):
    for a,t,code,amount in evidence.invest:
        candidates=evidence.purchases[a,t,amount]
        command,action,entity=candidates[0] if len(candidates)==1 else (None,None,None)
        decision=work.get((a,command))
        commissioned,_,deployed=evidence.completions.get((a,command),(None,None,None))
        if commissioned is not None and commissioned<t:
            commissioned=None
        start=max(0,t-1001)
        finish=min(end,commissioned+999) if commissioned is not None else None
        flow=evidence.operating[a]
        # ProductionFlow.start — граница перед первым учтённым тиком. При
        # модернизации исключаем смешанное окно со старой производительностью.
        plant=None
        if commissioned is not None and deployed and code in ('Construction','BuildingUpgrade','WorkshopModernization','WorkshopOutfit'):
            for w in windows:
                p=w.get('production',{}).get(str(deployed))
                if (p and p['actor']==a and p['enterprise']==deployed and commissioned<=p['start']<commissioned+1000
                        and p['lineTicks']>0 and p['start']+p['ticks']<=end):
                    plant=p
                    break
        yield dict(actor=a,paidTick=t,reason=code,capitalMinor=amount,action=action,entity=deployed or entity,command=command,
                   decisionId=decision,decisionTick=decisions.get((a,decision)),
                   commissionedTick=commissioned,beforeTicks=max(0,t-start-1),
                   beforeMinor=sum(flow[i] for i in range(start+1,t)),observedThrough=end,
                   afterTicks=finish-commissioned+1 if finish is not None else None,
                   afterMinor=sum(flow[i] for i in range(commissioned,finish+1)) if finish is not None else None,
                   utilization=plant['advanced']/plant['lineTicks'] if plant else None,
                   utilizationFromTick=plant['start']+1 if plant else None,
                   utilizationThroughTick=plant['start']+plant['ticks'] if plant else None,
                   lineTicks=plant['lineTicks'] if plant else None,
                   advancedTicks=plant['advanced'] if plant else None)


def prices(evidence, quotes):
    from bisect import bisect_right
    for actor,t,key,item,ask,through,n in sorted(quotes,key=lambda x:x[1]):
        sales=evidence.realized[actor,item]
        index=bisect_right(sales,through,key=lambda s:s[0])
        tick,units,revenue=sales[index] if index<len(sales) else (None,None,None)
        yield dict(actor=actor,item=item,firstTick=t,lastTick=through,evaluations=n,assessmentId=key,
                   offerMinor=ask,nextSaleTick=tick,waitTicks=tick-through if tick else None,units=units,
                   receivedMinor=revenue,realizedUnitMinor=revenue/units if units else None,
                   differenceMinor=revenue/units-ask if units else None)
