"""Ограниченная по числу строк сводка исследователя."""
import csv
import json
from collections import Counter, deque

from research_analysis import clean

NA = 'нет данных'


def fmt(x):
    if x is None:
        return NA
    if isinstance(x, float):
        return f'{x:.3f}'.rstrip('0').rstrip('.')
    if isinstance(x, (dict, list)):
        x = json.dumps(x, ensure_ascii=False, separators=(', ', '='))
    return str(x).replace('|', '\\|').replace('\n', ' ').replace('<', '&lt;')


def share(n, d):
    return f'{n}/{d} ({100*n/d:.1f}%)' if d and n is not None else NA


def table(headers, rows):
    def line(items):
        return '| ' + ' | '.join(map(fmt, items)) + ' |'
    if not rows:
        return []
    keep = [i for i in range(len(headers)) if any(row[i] not in (None, '') for row in rows)]
    if not keep:
        return []
    return [line(headers[i] for i in keep), line(['---'] * len(keep)),
            *(line('—' if row[i] is None else row[i] for i in keep) for row in rows), '']


def pairs(data, keys):
    labels = dict(requests='Запрошено решений', validIntents='Валидные ответы', revalidatedSelections='После проверки состояния',
                  appliedDecisions='Применено', fallbacks='Замены', latency='Задержка, мс', created='Поставлено в очередь',
                  sent='Передано адаптеру', completed='Завершено адаптером', responses='Успешные ответы', timeouts='Тайм-ауты',
                  discarded='Отброшено при публикации', errors='Ошибки', inputBytes='Вход, Б', outputBytes='Выход, Б',
                  queueMs='В очереди', latencyMs='Запросы', promptMs='Подготовка', validationMs='Проверка',
                  serverGenerationMs='Генерация', serverPromptMs='Обработка на сервере', serverLoadMs='Загрузка')
    return ' · '.join(f'{labels[key]} {fmt(data.get(key))}' for key in keys if data.get(key) is not None)


def coins(value):
    if not isinstance(value, int):
        return None
    whole, cents = divmod(abs(value), 100)
    return ('−' if value < 0 else '') + f'{whole},{cents:02d}'


def performance(s):
    p = s.progress
    hybrid = s.job.get('mode') == 'hybrid'
    early, late = [], deque(maxlen=6)
    previous = working = last = interval = None
    paused = 0

    def append(row):
        nonlocal paused
        if row is None:
            return
        phase = row.get('status') or row.get('phase')
        if phase == 'paused':
            paused += 1
            if paused > 1:
                return
        else:
            paused = 0
        values = [row.get('tick'), row.get('elapsedSeconds'), phase,
                  row.get('ticksPerSecond30'), row.get('ticksPerSecond60')]
        if hybrid:
            metrics = (row.get('modelQueue') or {}).get('metrics') or {}
            values.extend(metrics.get(k) for k in ('sent','inputBytes','queueMs','latencyMs'))
        (early if len(early) < 3 else late).append(values)

    for row in s.rows('performance.jsonl'):
        phase = row.get('status') or row.get('phase')
        if phase == 'running':
            last = row
            working = None
            if row.get('ticksPerSecond30') is not None or row.get('ticksPerSecond60') is not None:
                working = row
        if previous and previous.get('status', previous.get('phase')) == 'running' and (
                isinstance(previous.get('tick'), int) and isinstance(row.get('tick'), int)
                and previous['tick'] < row['tick'] and previous.get('phases') and row.get('phases')):
            interval = previous, row
        append(row)
        previous = row

    rates = p
    title = ''
    if p.get('status') == 'paused':
        rates = p.get('beforePause', working) or {}
        if rates:
            title = f'Перед паузой, последнее измерение t{fmt(rates.get("tick"))}. '
    windows = ' / '.join(fmt(rates.get(k)) for k in ('ticksPerSecond30','ticksPerSecond60'))
    if not rates or all(rates.get(k) is None for k in ('ticksPerSecond30','ticksPerSecond60')):
        windows = NA
    lines = ['## Производительность', '', f'{title}Окна 30 / 60 с — {windows} тик/с. '
             f'Средняя {fmt(p.get("ticksPerSecond"))} тик/с '
             + ('за активное время.' if 'activeSeconds' in p else 'по старому heartbeat, включая возможную паузу.'), '']
    facts = [('Heartbeat','heartbeatAt',''), ('Прошло','elapsedSeconds',' с'), ('Активно','activeSeconds',' с'),
             ('Ручная пауза','pauseSeconds',' с'), ('Пик памяти','peakWorkingSetBytes',' Б'),
             ('Checkpoint','checkpointBytes',' Б'), ('Экспорт','exportMilliseconds',' мс')]
    if hybrid:
        facts.append(('Ожидание модели','modelWaitSeconds',' с'))
    lines += [' · '.join(f'{label} {fmt(p[key])}{unit}' for label,key,unit in facts if p.get(key) is not None), '']
    scale = p.get('scale') or {}
    if scale:
        lines += [f'Масштаб коллекций измерен на t{fmt(scale.get("tick"))} · {fmt(scale)}.', '']
    if p.get('dataBytes'):
        lines += ['Размеры журналов в байтах — '+fmt({k:v for k,v in p['dataBytes'].items() if v is not None}), '']
    headers = ['Тик','От старта, с','Этап','30 с','60 с']
    if hybrid:
        headers.extend(['Отправлено','Вход, Б','Очередь, мс','Ответы, мс'])
    if early:
        lines += ['Начало и конец performance.jsonl. Для каждой паузы оставлена первая запись. '
                  'Длительность пауз приведена суммарно выше.', '']
        rows = early + list(late)
        if last and not any(r[1] == last.get('elapsedSeconds') for r in rows):
            rows.insert(len(early), [last.get(k) for k in ('tick','elapsedSeconds','status','ticksPerSecond30','ticksPerSecond60')]
                        + [None]*(len(headers)-5))
        lines += table(headers, rows)
    phases = p.get('phases') or {r['phase']: r for r in s.read('host-profile.json').get('phases', [])}
    if not phases and not interval:
        return lines
    lines += ['Вложенные фазы не складываются. В policy-and-feedback входят подготовка запроса и проверка ответа, '
              'в sampling-including-hash входит state-hash.', '']
    if interval:
        start, end = interval
        rows = []
        for name, value in end['phases'].items():
            before = start['phases'].get(name, {})
            def delta(key):
                if value.get(key) is not None and before.get(key) is not None:
                    return value[key] - before[key]
            calls, ms = delta('calls'), delta('milliseconds')
            if calls and calls > 0 and ms is not None:
                rows.append([name, calls, ms, ms/calls, delta('allocatedBytes')])
        if rows:
            lines += [f'Последний рабочий интервал t{start["tick"]}–t{end["tick"]}. Разности счётчиков. '
                      'Выделения за интервал не равны занятой памяти.', '']
            lines += table(['Этап','Вызовы','мс','мс/вызов','Выделено, Б'], sorted(rows,key=lambda r:-r[2]))
    if phases:
        lines += ['Накоплено с начала попытки.', '']
        lines += table(['Этап','Вызовы','мс'], [[k,v.get('calls'),v.get('milliseconds')] for k,v in phases.items()])
    return lines


def report(s):
    job, p, tick = s.job, s.progress, s.tick
    plan = s.meta.get('plan') or {}
    settings, manifest = s.read('resolved-settings.json'), s.read('manifest.json')
    applied = s.read('resolved-model.json')
    config = applied.get('configuration') or (manifest.get('model') or {}).get('configuration') or {}
    arm = job.get('arm')
    def input_file(name):
        return s.read(name+'.json', base='inputs/', limit=16*1024**2)
    economy = settings.get('economy') or input_file(f'{arm}/economy')
    study = s.read('model-study.json')
    model = config or input_file('model') or plan.get('modelData') or {}
    provider = applied.get('provider') or study.get('provider') or (manifest.get('model') or {}).get('mode') or job.get('modelProvider')
    conn = dict(model.get('openAi') or model.get('ollama') or {})
    if applied.get('ollamaTemperature') is not None:
        conn['temperature'] = applied['ollamaTemperature']
    design = plan.get('design') or {}
    final = s.status in ('succeeded', 'completed') and tick is not None and tick == job.get('ticks')
    kind = 'Итог' if final else 'Промежуточный снимок'
    samples = {}
    count = 0
    first = None
    for point in s.rows('economy-samples.jsonl'):
        if not count:
            first = point.get('tick')
        count += 1
        samples = point
    at = samples.get('tick')
    actors = samples.get('participants') or []
    fallback = False
    if not samples and not s.live and tick is not None:
        from research_city_report import participant_rows
        state, city = s.read('final-state.json'), s.read('public-economy.json')
        if state.get('tick') == tick:
            fallback = True
            at = tick
            actors = participant_rows(state, city, s.read('fleet.json') or None, s.read('development.json') or None)
            samples = dict(city, cityCapitalMinor=city.get('capitalMinor'))
            capital = s.read('economy-diagnostics.json').get('participants') or []
            for person in actors:
                parts = next((r.get('capital') for r in capital if r.get('actor') == person.get('actor')), None) or {}
                values = [parts.get(k) for k in ('landMinor','buildingsMinor','equipmentMinor')]
                if all(isinstance(v,int) for v in values):
                    person['propertyMinor'] = sum(values)
    execution = f'Состояние исполнения Runner — {fmt(p.get("status") or s.status)}.'
    if s.status == 'timeout':
        from datetime import datetime
        try:
            age = (datetime.fromisoformat(s.info['observedUtc']) -
                   datetime.fromisoformat(p['heartbeatAt'].replace('Z','+00:00'))).total_seconds()
            age_text = f'{max(0,age):.0f} с назад'
        except (KeyError, AttributeError, TypeError, ValueError):
            age_text = 'давность неизвестна'
        execution = (f'Истёк лимит родителя. Процесс завершён. Последний подтверждённый тик t{fmt(tick)}. '
                     f'Последний сигнал Runner ({age_text}) — {fmt(p.get("status"))}.')
        if s.diagnostic.get('cleanupSeconds') is not None:
            execution += (f' Родитель учёл {fmt(s.diagnostic.get("activeSeconds"))} с активного бюджета и '
                          f'{fmt(s.diagnostic["cleanupSeconds"])} с на завершение. Время Runner включает выгрузку.')
    lines = [f'# Delsk · {kind} · t{fmt(tick)} из {fmt(job.get("ticks"))}',
             '', f'{fmt(s.meta["id"])} / {fmt(job["id"])} / попытка {s.attempt}. '
             f'Выполнение до t{fmt(tick)}, экономика до t{fmt(at)}. '
             f'Статус задания в очереди — {fmt(job.get("status") if s.attempt == job.get("attempt") else s.status)}. '
             + execution, '',
             f'Капитал города на t{fmt(at)} в монетах — {fmt(coins(samples.get("cityCapitalMinor")))}. '
             f'Режим — {fmt(job.get("mode"))}.', '', '## Паспорт', '',
             f'Формат 1 · снимок {s.info["snapshotId"]} · UTC {s.info["observedUtc"]}',
             '', f'Старт t{fmt(s.start)} · seed {fmt(job.get("seed"))} · карта {fmt(manifest.get("mapId") or plan.get("scenario"))} '
             f'· участников {fmt(manifest.get("participantCount") or len(actors) or None)}',
             '', ' · '.join(label+' '+fmt(value) for label,value in (
                 ('Commit', manifest.get('commit') or s.meta.get('commit')),
                 ('Сборка подтверждена', {True:'да', False:'нет'}.get(s.meta.get('commitVerified'))),
                 ('Правила', p.get('rulesVersion') or manifest.get('rulesVersion')),
                 ('Конфигурация', p.get('configHash') or manifest.get('configHash'))) if value is not None),
             '', '## Условия запуска', '',
             f'Профиль {fmt(plan.get("economy"))} → {fmt(economy.get("id"))}. Изменения к профилю по сохранённому плану — {fmt(design.get("economy"))}. '
             f'Факторы варианта — {fmt(job.get("factors"))}.',
             '', f'Запись — {fmt(job.get("recording"))}. Интервал восстановления, тиков — {fmt(job.get("checkpointInterval"))}. '
             f'Лимит попытки, с — {fmt(job.get("timeoutSeconds"))}. Выборы — {fmt(plan.get("electionPolicy"))}.',
             '', 'Настройки взяты из resolved-settings и входов серии. Полные значения и версии доступны в ZIP. '
             'Индивидуальные правки показаны относительно шаблона.', '']
    rows = []
    controllers = settings.get('controllers') or []
    templates = {a.get('actorId'): a for a in design.get('actors', [])}
    for controller in controllers:
        state = controller.get('state') or {}
        cfg = state.get('settings') or {}
        if state.get('baseline'):
            baseline = state['baseline']
            try:
                cfg = json.loads(baseline['stateJson'])['settings']
            except (KeyError, TypeError, ValueError):
                pass
        actor = cfg.get('actorId') or state.get('actorId')
        a = templates.get(actor, {})
        rows.append([actor, a.get('template', cfg.get('difficulty')), controller.get('kind'),
                     cfg.get('decisionIntervalTicks'), coins(cfg.get('cashReserveMinor')), a.get('settings')])
    lines += table(['ID', 'Шаблон', 'Контроллер', 'Шаг, тики', 'Резерв, мон.', 'Правки'], rows)
    lines += ['## Экономика', '', f'economy-samples.jsonl · {count} срезов t{fmt(first)}–t{fmt(at)}. '
              'Штатно на старте, t1, каждые 30 тиков и в конце. Последний доступный срез, суммы в монетах. В первичных данных Minor обозначает сотые доли монеты. '
              'Имущество включает землю, здания и оборудование. Капитал учитывает также запасы и обязательства. '
              'Оборот — сумма оплат. Прибыль из изменения капитала не вычисляется.', '',
              f'Деньги участников {fmt(coins(samples.get("participantCashMinor")))} · казна {fmt(coins(samples.get("treasuryBalanceMinor")))} '
              f'· торговый оборот {fmt(coins(samples.get("tradeTurnoverMinor")))} · добыто {fmt(samples.get("harvested"))} ед. '
              f'· произведено {fmt(samples.get("produced"))} ед. · занято {fmt(samples.get("employed"))} из {fmt(samples.get("population"))} человек.',
              '']
    if fallback:
        lines += ['Использованы final-state, public-economy и economy-diagnostics на конечном тике.', '']
    agents = {}
    file = s.files.get(s.prefix+'agents.csv')
    if file and at is not None:
        try:
            with s.open_frozen(s.prefix+'agents.csv') as source:
                rows = csv.DictReader(raw.decode('utf-8-sig') for raw in source)
                if not {'tick', 'actor_id'} <= set(rows.fieldnames or ()):
                    raise ValueError()
                for row in rows:
                    if row.get('tick') == str(at):
                        agents[row.get('actor_id')] = row
        except (OSError, ValueError, csv.Error) as error:
            s.record(s.prefix+'agents.csv', 'таблица участников недоступна или повреждена', error)
    rows = []
    for a in actors:
        extra = agents.get(str(a.get('actor')), {})
        rows.append([coins(a.get(k)) if k.endswith('Minor') else a.get(k) for k in ('actor','cashMinor','propertyMinor','capitalMinor','productionBuildings',
                     'workingProductions','vehicles','maximumProductionLevel','industrialXp')] +
                    [extra.get(k) for k in ('equipment','headcount','stock_units')])
    lines += table(['ID','Деньги','Имущество','Капитал','Цехи','Работают','Машины','Уровень max','XP',
                    'Техника','Штат','Запас, ед.'], rows)
    if agents:
        lines += ['Штат, техника и запасы — agents.csv на том же тике.', '']
    lines += ['Прочерк или отсутствие столбца означает отсутствие измерения.', '']
    q = (p.get('modelQueue') or {}).get('metrics') or {}
    m = study.get('currentAttempt') or study.get('total') or p.get('decisions') or {}
    if not m and not s.live and s.start in (None, 0):
        traces = Counter()
        reasons = Counter()
        for row in s.rows('model-decisions.jsonl'):
            trace = row.get('trace') or {}
            outcome = trace.get('resolution')
            if outcome:
                traces[outcome] += 1
            if outcome == 'FallbackResolved':
                reasons[trace.get('reasonCode')] += 1
            if row.get('coreAccepted') is not None:
                traces['known'] += 1
                traces['applied'] += int(row['coreAccepted'] > 0)
        if traces:
            m = dict(requests=traces['Requested'], resolved=traces['ModelResolved']+traces['FallbackResolved'],
                     appliedDecisions=traces['applied'] if traces['known']==traces['ModelResolved'] else None,
                     fallbacks=traces['FallbackResolved'], fallbackReasons=dict(reasons))
    if job.get('mode') != 'algorithmic' and (job.get('mode') == 'hybrid' or study or q):
        lines += ['## Модель', '']
        timing = 'controlled, ожидание на границе решения' if job.get('modelWait') else plan.get('modelTiming')
        lines += [f'Провайдер {fmt(provider)} · ID модели {fmt(conn.get("model"))} · режим {fmt(timing)} '
                  f'· политика замены {fmt(study.get("policy") or job.get("modelStudy") or plan.get("modelStudy"))}.',
                  '', f'Параметры запроса из resolved-model, manifest или inputs/model.json — {fmt(conn)}. '
                  f'Очередь и тайм-аут одного запроса (мс) — {fmt(model.get("runtime"))}. Политика — {fmt(model.get("policy"))}. '
                  f'Привязки участников — {fmt(model.get("bindings"))}. Digest — {fmt((manifest.get("model") or {}).get("modelDigest"))}.',
                  '', 'По model-study, heartbeat или model-decisions текущей попытки. Знаменатель — разрешённые решения, включая замены. '
                  'Применено, если Core принял хотя бы одну команду решения.', '',
                  f'Применено {share(m.get("appliedDecisions"), m.get("resolved"))} · '
                  f'замены {share(m.get("fallbacks"),m.get("resolved"))} · причины {fmt(m.get("fallbackReasons"))}.',
                  '', pairs(m, ['requests','validIntents','revalidatedSelections','appliedDecisions','fallbacks','latency']),
                  '', pairs(q, ['created','sent','completed','responses','timeouts','discarded','errors']),
                  '', pairs(q, ['inputBytes','outputBytes','queueMs','latencyMs','promptMs','validationMs','serverGenerationMs','serverPromptMs','serverLoadMs']),
                  '', f'Токены вход/выход по известным ответам — {fmt(q.get("promptTokens",m.get("promptTokens")))} / '
                  f'{fmt(q.get("completionTokens",m.get("completionTokens")))}. '
                  'Время в мс суммарно по запросам, объём текста UTF-8. Очередь и ответы могут перекрываться.', '']
        if tick is not None and s.start is not None and tick > s.start and m.get('requests') is not None:
            lines += [f'Создано на 100 тиков — {100*m["requests"]/(tick-s.start):.2f}.', '']
        transcript = Counter()
        models = Counter()
        requests = {}
        for record in s.rows('model-decisions.jsonl'):
            trace = record.get('trace') or {}
            if trace.get('resolution') != 'Requested':
                continue
            t = record.get('tick')
            if not isinstance(t, int) or s.start is not None and t < s.start:
                continue
            window = requests.setdefault(t//100, [0,0,0])
            window[0] += 1
            try:
                prompt = json.loads(trace['requestJson'])['prompt']
                window[1] += 1
                window[2] += len(prompt.encode())
            except (ValueError, KeyError, TypeError, AttributeError):
                pass
        for row in s.rows('model-transcripts.jsonl'):
            transcript[row.get('status')] += 1
            reply = row.get('reply') or {}
            if reply.get('model'):
                models[reply['model']] += 1
        if requests:
            blocks = sorted(requests)
            shown = sorted(set(blocks[:3]+blocks[-3:]))
            lines += ['model-decisions.jsonl · первые и последние три непустых блока по 100 тиков. '
                      'Крайние блоки могут быть неполными. Размер учитывает только известные промпты.', '']
            lines += table(['Тики','Запрошено','Известен размер','Средний вход, Б'],
                           [[f'{i*100}–{i*100+99}', *requests[i][:2],
                             requests[i][2]/requests[i][1] if requests[i][1] else None] for i in shown])
        lines += [f'Журнал транспорта (отдельное время наблюдения) — {fmt(dict(transcript) or None)}. '
                  f'ID в ответах — {fmt(dict(models) or None)}.', '']
    lines += performance(s)
    lines += ['## События и ограничения', '']
    failure = p.get("failure") or s.summary.get("failure") or s.diagnostic or job.get("error")
    if failure:
        lines += ['Ошибка — '+fmt(failure), '']
    if p.get('checkpointWarning'):
        lines += ['Предупреждение сохранения — '+fmt(p['checkpointWarning']), '']
    events = Counter()
    for row in s.rows('events.jsonl' if s.prefix+'events.jsonl' in s.files else 'live-events.jsonl'):
        events[row.get('type')] += 1
    if events:
        lines += ['Частые типы событий до границы снимка — '+fmt(dict(events.most_common(8))), '']
    if samples.get('recentEvents'):
        lines += ['Последние события экономического среза (до пяти).', '']
    lines += table(['Тик','Тип','Участник','Причина'], [[e.get(k) for k in ('tick','type','actor','reason')]
                     for e in samples.get('recentEvents', [])[-5:]])
    passport=s.read('resources.json')
    if passport and all(key in passport for key in ('granted','requested','hardware','changes')):
        limits=passport['granted']
        hw=passport['hardware']
        pool=passport.get('executors',{})
        phases=p.get('phases') or {}
        lines += ['## Производительность и ресурсы','',
            'SHA сборки — '+fmt(passport.get('sha'))+'. Лимиты относятся к моменту допуска. Нагрузка включает служебные потоки.',
            '', 'Запрошено — '+fmt(passport['requested']), '', 'Выделено — '+fmt(limits),
            '', 'Изменения для следующих запусков — '+fmt(passport['changes']), '',
            'Оборудование при запуске — '+fmt(hw), '',
            'CPU, с — '+fmt(p.get('cpuSeconds'))+' · пик памяти, Б — '+fmt(p.get('peakWorkingSetBytes'))+
            ' · проверок с помощником — '+fmt(p.get('parallelChecks')), '',
            'Ожидание модели, с — '+fmt(p.get('modelWaitSeconds'))+' · экспорт, мс — '+fmt(p.get('exportMilliseconds'))+
            ' · очередь слотов, мс — '+fmt(pool.get('queueMs'))+' · исполнение, мс — '+fmt(pool.get('executionMs')), '',
            'Фазы перекрываются. Неизвестная GPU не подтверждает размещение модели.', '']
        lines+=table(['Фаза','мс'],[[k,v.get('milliseconds')] for k,v in phases.items() if isinstance(v,dict)])
        lines+=table(['Исполнитель','GPU подтверждена','Загружено','Ошибка'],
                     [[e['id'],e.get('confirmed') or 'неизвестно',e.get('loaded'),e.get('error') or e.get('lastError')]
                      for e in pool.get('items',[])])
        routes=Counter((r.get('job'),r.get('actor'),r.get('executor'),r.get('model'),r.get('outcome'))
                       for r in s.rows('executor-requests.jsonl'))
        lines+=table(['Мир','NPC','Исполнитель','Модель','Ответ','Число'],[[*k,n] for k,n in routes.items()])
    warnings = []
    for name, (path, size, _) in s.files.items():
        if not name.endswith('.stderr.log'):
            continue
        try:
            with s.open_frozen(name) as stderr:
                warnings.extend(clean(stderr.read(min(size, 2048)).decode('utf-8', 'replace')).splitlines()[:3])
        except (OSError, ValueError) as error:
            s.record(name, 'журнал ошибок недоступен или заменён', error)
    if warnings:
        lines += ['Начало stderr, до трёх строк и 2048 байт.', '', *[fmt(v) for v in warnings], '']
    if not final:
        lines += ['Пакет текущего снимка содержит доступные на границе данные. Финальные CSV и журналы могут '
                  'ещё отсутствовать. Изменяемые checkpoint активной попытки исключены.', '']
    lines += ['В ZIP файл /manifest.json описывает пакет, границы и контрольные суммы. '
              f'Исходный манифест прогона /{s.prefix}manifest.json '
              + ('включён.' if manifest else 'недоступен на границе снимка.'), '']
    if s.notes:
        groups = {}
        for name, reason in list(s.notes.items())[:12]:
            groups.setdefault(reason, []).append('/'+fmt(name))
        lines += ['Пропуски и исключения (до 12 путей)', '']
        lines += ['- '+fmt(reason)+' — '+', '.join(names) for reason, names in groups.items()]
    return '\n'.join(lines)+'\n'
