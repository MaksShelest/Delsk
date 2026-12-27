"""Чтение уже записанных экспортов Core. Новых экономических правил здесь нет.
Author: Шелестов Максим Евгеньевич.
"""
import csv
import json
from pathlib import Path
from research_health import matching_diagnostics, simulation_health
from research_industry import industry, tables as industry_tables
from research_lab_launch import verified_attempt_commit

CANONICAL = 'tick,participant_cash_minor,wages_minor,treasury_minor,harvested,produced,exported,state_hash,population,unemployed'
LEGACY_ENERGY = 'tick,participant_cash_minor,wages_minor,energy_minor,harvested,produced,exported,state_hash,population,unemployed'


def ident(value):
    if isinstance(value, dict):
        return value.get('value', value.get('Value'))
    return value


def load_json(path):
    file = Path(path)
    if not file.is_file():
        return None
    return json.loads(file.read_text(encoding='utf-8-sig'))


def stream_jsonl(path):
    file = Path(path)
    if not file.is_file():
        return
    with file.open(encoding='utf-8') as stream:
        for line in stream:
            text = line.strip()
            if not text:
                continue
            try:
                yield json.loads(text)
            except json.JSONDecodeError:
                yield {'_invalid': True}


def thin(points, limit=240, keys=()):
    if len(points) <= limit:
        return points
    if keys:
        # Сохраняем первый и последний замеры и экстремумы каждой серии в каждом интервале.
        buckets = max(1, (limit - 2) // (2 * len(keys)))
        step = (len(points) + buckets - 1) // buckets
        indices = {0, len(points)-1}
        for start in range(0, len(points), step):
            for key in keys:
                available = [i for i in range(start, min(start+step, len(points))) if points[i].get(key) is not None]
                if available:
                    indices.add(min(available, key=lambda i: points[i][key]))
                    indices.add(max(available, key=lambda i: points[i][key]))
        return [points[i] for i in sorted(indices)]
    step = max(1, (len(points) + limit - 1) // limit)
    chosen = points[::step]
    if points and points[-1] not in chosen:
        chosen.append(points[-1])
    return chosen


def read_metrics(folder):
    path = Path(folder)/'metrics.csv'
    if not path.is_file():
        return dict(kind='missing', rows=[], note='metrics.csv ещё нет.')
    with path.open(encoding='utf-8', newline='') as stream:
        header = stream.readline().strip()
        if header == LEGACY_ENERGY:
            return dict(kind='energy_minor', rows=[], note='Заголовок energy_minor — старая колонка расхода. Она не казна, график казны по ней не строится.')
        if header != CANONICAL:
            return dict(kind='unknown', rows=[], note='Неизвестный заголовок metrics.csv. Колонки не угадываются.')
        rows = []
        for raw in csv.DictReader(stream, fieldnames=header.split(',')):
            try:
                rows.append(dict(tick=int(raw['tick']), treasuryMinor=int(raw['treasury_minor']), wagesMinor=int(raw['wages_minor']),
                                 participantCashMinor=int(raw['participant_cash_minor']), harvested=int(raw['harvested']),
                                 produced=int(raw['produced']), population=int(raw['population']), unemployed=int(raw['unemployed'])))
            except (KeyError, TypeError, ValueError):
                continue
    document = load_json(Path(folder)/'metrics-format.json')
    confirmed = isinstance(document, dict) and document.get('version') == 1 and document.get('treasuryColumn') == 'treasury_minor'
    note = 'treasury_minor — баланс счёта казны. Подтверждено metrics-format.json.' if confirmed else 'Заголовок treasury_minor совпадает с форматом с P13: это баланс счёта казны, не расход энергии. Файла версии формата нет, поэтому это чтение исторического заголовка, а не миграция старых чисел.'
    return dict(kind='treasury', confirmed=confirmed,
                rows=thin(rows, keys=('treasuryMinor','wagesMinor','participantCashMinor','harvested','produced','population','unemployed')),
                sourceRows=len(rows), note=note)


def count_events(folder, sectors=None):
    built = {}
    demolished = 0
    recent = []
    invalid = 0
    total = 0
    interesting = {'BuildingConstructed', 'BuildingDemolished', 'BuildingUpgraded', 'ProductionCompleted', 'DeliveryReceived', 'CapitalSaleSettled'}
    for event in stream_jsonl(Path(folder)/'events.jsonl'):
        if event.get('_invalid'):
            invalid += 1
            continue
        total += 1
        if sectors:
            sectors.observe(event)
        kind = event.get('type')
        if kind == 'BuildingConstructed':
            key = event.get('reasonCode') or 'unknown'
            built[key] = built.get(key, 0) + 1
        elif kind == 'BuildingDemolished':
            demolished += 1
        if kind in interesting:
            recent.append(dict(tick=event.get('tick'), type=kind, actor=ident(event.get('actorId')), reason=event.get('reasonCode') or '', item=event.get('itemId') or ''))
            if len(recent) > 12:
                recent = recent[-12:]
    return dict(total=total, invalidLines=invalid, constructed=sum(built.values()), constructedByType=built, demolished=demolished, recent=recent)


def samples(folder):
    rows = []
    invalid = 0
    for line in stream_jsonl(Path(folder)/'economy-samples.jsonl'):
        if line.get('_invalid'):
            invalid += 1
            continue
        rows.append(line)
    return thin(rows,keys=('treasuryBalanceMinor','municipalMinor','population','employed','unemployed','potentialCapacity',
                           'fundedVacancies','harvested','produced')), invalid


def participant_rows(final, city, fleet=None, development=None):
    accounts = {ident(item.get('id')): item for item in (final or {}).get('accounts') or []}
    people = {ident(item.get('actor')): item for item in (city or {}).get('participants') or []}
    buildings = (final or {}).get('buildings') or []
    enterprises = (final or {}).get('enterprises') or []
    xp = {}
    for grant in (development or {}).get('grants', []):
        actor = ident(grant.get('owner'))
        xp[actor] = xp.get(actor, 0) + grant['xp']
    rows = []
    for person in (final or {}).get('participants') or []:
        actor = ident(person.get('id'))
        account = accounts.get(ident(person.get('accountId'))) or {}
        capital = people.get(actor) or {}
        owned = [item for item in buildings if ident(item.get('ownerId')) == actor]
        factories = [item for item in enterprises if ident(item.get('ownerId')) == actor]
        # У многолинейного цеха старые поля на самом предприятии описывают первую линию.
        workshop_sets = [e.get('workshops') or [e] for e in factories]
        staffed = sum(any(w.get('enabled') and (w.get('staff') or 0) > 0 for w in lines) for lines in workshop_sets)
        rows.append(dict(actor=actor, human=actor == 1, cashMinor=account.get('balanceMinor'), capitalMinor=capital.get('capitalMinor'),
                         buildings=len(owned), productionBuildings=sum(1 for item in owned if item.get('kind') == 'Production'),
                         staffedProductions=staffed, busy=bool(person.get('busy')),
                         maximumProductionLevel=max((item.get('level',1) for item in factories),default=None),
                         industrialXp=None if development is None else xp.get(actor,0),
                         vehicles=None if fleet is None else sum(ident(v.get('owner'))==actor for v in fleet.get('vehicles', [])),
                         productionReasons=[w['reasonCode'] for lines in workshop_sets for w in lines if w.get('reasonCode')]))
    return rows


def contract_counts(contracts):
    counts = {}
    for item in contracts or []:
        status = item.get('status') or 'unknown'
        counts[status] = counts.get(status, 0) + 1
    return counts


def report(folder):
    folder = Path(folder)
    summary = load_json(folder/'summary.json') or {}
    final = load_json(folder/'final-state.json')
    city = load_json(folder/'public-economy.json')
    manifest = load_json(folder/'manifest.json') or {}
    def optional(name):
        path = folder / name
        try:
            data = load_json(path) if not path.is_symlink() else None
        except (OSError, ValueError, RecursionError):
            return {}
        return data if isinstance(data, dict) else {}
    diagnostic, passport = optional('economy-diagnostics.json'), optional('resources.json')
    status = {2: 'cancelled', 124: 'timeout'}.get(passport.get('exitCode'), summary.get('status'))
    health = simulation_health(summary, diagnostic, optional('run-progress.json'), status=status,
                               roads=None if diagnostic.get('movement') else optional('roads.json'))
    from research_windows import snapshot_detail
    verified=matching_diagnostics(summary, diagnostic)
    production = industry(verified, optional('services.json'))
    metrics = read_metrics(folder)
    from research_sectors import Sectors, tables
    sectors = Sectors(optional('scenario.json'), final)
    events = count_events(folder,sectors) if (folder/'events.jsonl').is_file() else None
    grouped = sectors.report(verified if production else {},optional('opening.json'),
                             events and not events['invalidLines'] and status=='succeeded' and
                             (final or {}).get('tick')==summary.get('tick'), participant_rows(final,city) if final else ())
    series, broken = samples(folder)
    from research_trading import snapshot, trading_tables
    trading = snapshot(series[-1] if series else None)
    from research_households import describe, experiment_tables
    rules=(optional('scenario.json').get('economy') or {}).get('movement') or {}
    households=describe(optional('resolved-settings.json'),series[-1] if series else {},verified,
                        speed=rules.get('movementPercent',100)/100)
    commerce, commercial = {}, []
    if (folder/'commerce.jsonl').is_file() and not (folder/'commerce.jsonl').is_symlink():
        from research_commerce import project, summarize, tables as commerce_tables
        result=summarize(map(project,stream_jsonl(folder/'commerce.jsonl')),trading=trading,sectors=grouped)
        commerce=result['summary']
        commercial=commerce_tables(result)
    accounts = {item.get('kind'): item for item in (final or summary).get('accounts') or []} if final or summary else {}
    treasury = (accounts.get('Treasury') or {}).get('balanceMinor')
    wages = (accounts.get('WagesSink') or {}).get('balanceMinor')
    demand = (final or {}).get('capitalDemand') or summary.get('capitalDemand')
    periods = (demand or {}).get('periods') or []
    order_budget = periods[-1].get('monetaryBudgetMinor') if periods else None
    municipal = None if city is None else city.get('municipalMinor')
    flows = (final or {}).get('flows') or []
    buildings = (final or {}).get('buildings') or []
    limitations = []
    if diagnostic.get('industrial') and not production and diagnostic.get('observedTicks'):
        limitations.append('Промышленные показатели недоступны. Проверьте полноту интервалов, хеш и сверку счётчиков.')
    if status != 'succeeded':
        limitations.append('Прогон не завершён успешно. Эти числа не входят в сравнительную статистику.')
    if metrics['kind'] == 'energy_minor':
        limitations.append(metrics['note'])
    elif metrics['kind'] == 'treasury':
        limitations.append(metrics['note'])
        limitations.append('Колонка participant_cash_minor — баланс личного счёта первого участника. Источник его решений задан планом.')
        limitations.append('Колонка wages_minor — выплаченные зарплаты до расходования дохода жителями. Баланс WagesSink уменьшен на покупки жителей и удержанный подоходный налог.')
    if treasury is None:
        limitations.append('Баланс счёта казны в итоговом снимке не найден.')
    if municipal is not None and treasury is not None and municipal != treasury:
        limitations.append('Муниципальный капитал больше кассы на дорожную дебиторку: municipalMinor = баланс казны + BillingReceivable города.')
    if order_budget is None:
        limitations.append('Бюджет заказов столицы в этом снимке не записан.')
    else:
        limitations.append('Бюджет заказов — monetaryBudgetMinor последнего периода спроса. Это не деньги казны.')
    limitations.append('Построено за исследование — события BuildingConstructed. Существует на конце — здания итогового снимка, без снесённых. Действующие производства — включённые линии со штатом больше нуля; public-economy.activeProductions считает то же для ступени города.')
    limitations.append('Добыто и произведено — накопленные потоки с начала партии, не прирост последнего тика.')
    limitations.append('Деньги NPC — баланс их счёта. Капитал — оценка активов PublicEconomy, не тот же остаток.')
    if broken:
        limitations.append('В economy-samples.jsonl есть оборванная строка. Она пропущена.')
    if not series and metrics['kind'] != 'treasury':
        limitations.append('Промежуточных срезов нет. Краткий режим показывает экономику после завершения, когда записаны metrics.csv и final-state.json.')
    from research_migration import population_history
    community=population_history(verified)
    commit = verified_attempt_commit(passport, manifest)
    return dict(
        complete=status == 'succeeded', status=status, failure=summary.get('failure'),
        cityEconomy=households,community=community, measurements=snapshot_detail(verified,
            series[0].get('treasuryBalanceMinor') if series and series[0].get('tick')==0 else None),
        industryState='ready' if production else 'inconsistent' if verified.get('industrial') else 'missing',
        health=health, transport=verified.get('transport'),
        shops=verified.get('shops'), sectors=grouped, trading=trading, commerce=commerce, industrial=experiment_tables(households)+trading_tables(trading)+commercial+tables(grouped)+industry_tables(production), performance=production.get('performance', []),
        tick=summary.get('tick') if summary else (series[-1].get('tick') if series else None),
        elapsedMilliseconds=summary.get('elapsedMilliseconds'),
        identity=dict(scenarioId=manifest.get('scenarioId'), seed=manifest.get('seed'), economyProfileId=manifest.get('economyProfileId'),
                      rulesVersion=manifest.get('rulesVersion'), commit=commit,
                      commitNote=None if commit else 'Коммит Git для этих DLL не подтверждён. Сверяйте хеши файлов в паспорте.'),
        treasuryBalanceMinor=treasury, municipalMinor=municipal, orderBudgetMinor=order_budget, wagesSinkMinor=wages,
        population=None if city is None else city.get('population'), employed=None if city is None else city.get('employed'),
        unemployed=None if city is None else city.get('unemployed'), activeProductions=None if city is None else city.get('activeProductions'),
        grossOutputMinor=None if city is None else city.get('grossOutputMinor'),
        buildings=dict(existing=None if final is None else len(buildings),
                       production=None if final is None else sum(1 for item in buildings if item.get('kind') == 'Production'),
                       warehouse=None if final is None else sum(1 for item in buildings if item.get('kind') == 'Warehouse'),
                       shop=None if final is None else sum(1 for item in buildings if item.get('kind') == 'Shop'),
                       constructed=None if events is None else events['constructed'], constructedByType=None if events is None else events['constructedByType'],
                       demolished=None if events is None else events['demolished']),
        flows=None if final is None else dict(harvested=sum(item.get('harvested') or 0 for item in flows), produced=sum(item.get('produced') or 0 for item in flows),
                   exported=sum(item.get('exported') or 0 for item in flows)),
        contracts=contract_counts((final or {}).get('deliveryContracts') or summary.get('deliveryContracts')),
        participants=participant_rows(final, city, load_json(folder/'fleet.json'), load_json(folder/'development.json')),
        elections=(final or {}).get('elections'),
        metrics=metrics, samples=series, events=events, limitations=limitations)
