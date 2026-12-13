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
    return [line(headers), line(['---'] * len(headers)), *(line(row) for row in rows), ''] if rows else [NA, '']


def pairs(data, keys):
    labels = dict(requests='Запрошено решений', validIntents='Валидные ответы', revalidatedSelections='После проверки состояния',
                  appliedDecisions='Применено', fallbacks='Замены', latency='Задержка, мс', created='Поставлено в очередь',
                  sent='Передано адаптеру', completed='Завершено адаптером', responses='Успешные ответы', timeouts='Тайм-ауты',
                  discarded='Отброшено при публикации', errors='Ошибки', inputBytes='Вход, Б', outputBytes='Выход, Б',
                  queueMs='В очереди', latencyMs='Запросы', promptMs='Подготовка', validationMs='Проверка',
                  serverGenerationMs='Генерация', serverPromptMs='Обработка на сервере', serverLoadMs='Загрузка')
    return ' · '.join(f'{labels[key]} {fmt(data.get(key))}' for key in keys)


def report(s):
    job, p, tick = s.job, s.progress, s.tick
    plan = s.meta.get('plan') or {}
    settings, manifest = s.read('resolved-settings.json'), s.read('manifest.json')
    applied = s.read('resolved-model.json')
    config = applied.get('configuration') or (manifest.get('model') or {}).get('configuration') or {}
    arm = job.get('arm')
    def input_file(name):
        entry = s.files.get('inputs/'+name+'.json')
        if entry and entry[1] < 16*1024**2:
            try:
                return clean(json.loads(entry[0].read_bytes()))
            except (ValueError, OSError):
                pass
        return {}
    economy = settings.get('economy') or input_file(f'{arm}/economy')
    study = s.read('model-study.json')
    model = config or input_file('model') or plan.get('modelData') or {}
    provider = applied.get('provider') or study.get('provider') or (manifest.get('model') or {}).get('mode') or job.get('modelProvider')
    conn = model.get('openAi') or model.get('ollama') or {}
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
    lines = [f'# Delsk · {kind} · t{fmt(tick)} из {fmt(job.get("ticks"))}',
             '', f'{fmt(s.meta["id"])} / {fmt(job["id"])} / попытка {s.attempt} · {fmt(s.status)}. '
             f'Капитал города на t{fmt(at)} в сотых монеты — {fmt(samples.get("cityCapitalMinor"))}. '
             f'Режим — {fmt(job.get("mode"))}.', '', '## Паспорт', '',
             f'Формат 1 · снимок {s.info["snapshotId"]} · UTC {s.info["observedUtc"]}',
             '', f'Старт t{fmt(s.start)} · seed {fmt(job.get("seed"))} · карта {fmt(manifest.get("mapId") or plan.get("scenario"))} '
             f'· участников {fmt(manifest.get("participantCount") or len(actors) or None)}',
             '', f'Commit {fmt(manifest.get("commit") or s.meta.get("commit"))} · подтверждён {fmt(s.meta.get("commitVerified"))} '
             f'· правила {fmt(p.get("rulesVersion") or manifest.get("rulesVersion"))} · конфигурация {fmt(p.get("configHash") or manifest.get("configHash"))}',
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
                     cfg.get('decisionIntervalTicks'), cfg.get('cashReserveMinor'), a.get('settings')])
    lines += table(['ID', 'Шаблон', 'Контроллер', 'Шаг, тики', 'Резерв, сотые', 'Правки'], rows)
    lines += ['## Экономика', '', f'economy-samples.jsonl · {count} срезов t{fmt(first)}–t{fmt(at)}. '
              'Штатно на старте, t1, каждые 30 тиков и в конце. Последний доступный срез, суммы в сотых монеты. '
              'Имущество включает землю, здания и оборудование. Капитал учитывает также запасы и обязательства. '
              'Оборот — сумма оплат. Прибыль из изменения капитала не вычисляется.', '',
              f'Деньги участников {fmt(samples.get("participantCashMinor"))} · казна {fmt(samples.get("treasuryBalanceMinor"))} '
              f'· торговый оборот {fmt(samples.get("tradeTurnoverMinor"))} · добыто {fmt(samples.get("harvested"))} ед. '
              f'· произведено {fmt(samples.get("produced"))} ед. · занято {fmt(samples.get("employed"))} из {fmt(samples.get("population"))} человек.',
              '']
    if fallback:
        lines += ['Использованы final-state, public-economy и economy-diagnostics на конечном тике.', '']
    agents = {}
    file = s.files.get(s.prefix+'agents.csv')
    if file and at is not None:
        with file[0].open(encoding='utf-8-sig') as source:
            for row in csv.DictReader(source):
                if row.get('tick') == str(at):
                    agents[row.get('actor_id')] = row
    rows = []
    for a in actors:
        extra = agents.get(str(a.get('actor')), {})
        rows.append([a.get(k) for k in ('actor','cashMinor','propertyMinor','capitalMinor','productionBuildings',
                     'workingProductions','vehicles','maximumProductionLevel','industrialXp')] +
                    [extra.get(k) for k in ('equipment','headcount','stock_units')])
    lines += table(['ID','Деньги','Имущество','Капитал','Цехи','Работают','Машины','Уровень max','XP',
                    'Техника','Штат','Запас, ед.'], rows)
    lines += ['Штат, техника и запасы — agents.csv на том же тике. Отсутствие строки не означает нулевой результат.', '',
              '## Модель', '']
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
    if job.get('mode') == 'hybrid' or study or q:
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
    else:
        lines += ['Алгоритмический прогон.' if job.get('mode') == 'algorithmic' else NA, '']
    lines += ['## Производительность', '', f'Heartbeat {fmt(p.get("heartbeatAt"))}. '
              f'Прошло {fmt(p.get("elapsedSeconds"))} с · активно {fmt(p.get("activeSeconds"))} с · '
              f'пауза {fmt(p.get("pauseSeconds"))} с · ожидание модели {fmt(p.get("modelWaitSeconds"))} с. '
              f'Средняя {fmt(p.get("ticksPerSecond"))} тик/с '
              + ('за активное время, включая ожидание.' if 'activeSeconds' in p else 'по старому heartbeat, включая возможную паузу.'),
              '', f'Окна 30 / 60 с — {fmt(p.get("ticksPerSecond30"))} / {fmt(p.get("ticksPerSecond60"))} тик/с. '
              f'Память Runner {fmt(p.get("workingSetBytes"))} байт · пик {fmt(p.get("peakWorkingSetBytes"))}. '
              f'Checkpoint {fmt(p.get("checkpointBytes"))} байт · экспорт Runner {fmt(p.get("exportMilliseconds"))} мс.',
              '', f'Размеры журналов, байт — {fmt(p.get("dataBytes"))}. Масштаб — {fmt(p.get("scale"))}.',
              '', 'performance.jsonl · примерно каждые 5 с и при смене этапа. Первые две и последние шесть записей. '
              'Время от старта попытки, счётчики накопительные.', '']
    head, tail = [], deque(maxlen=6)
    for row in s.rows('performance.jsonl'):
        metrics = (row.get('modelQueue') or {}).get('metrics') or {}
        (head if len(head)<2 else tail).append([row.get(k) for k in ('tick','elapsedSeconds','phase','ticksPerSecond30','ticksPerSecond60')] +
                                              [metrics.get(k) for k in ('sent','inputBytes','queueMs','latencyMs')])
    lines += table(['Тик','с','Этап','30 с','60 с','Отправлено','Вход, Б','Очередь, мс','Ответы, мс'],head+list(tail))
    phases = p.get('phases') or {r['phase']: r for r in s.read('host-profile.json').get('phases', [])}
    lines += ['Время этапов по монотонным часам. Вложенные этапы и ожидания не складывать. '
              'В policy-and-feedback входят подготовка запроса и проверка ответа, в sampling-including-hash входит state-hash.', '']
    lines += table(['Этап','Вызовы','мс'], [[k,v.get('calls'),v.get('milliseconds')] for k,v in phases.items()])
    lines += ['## События и ограничения', '', f'Ошибка — {fmt(p.get("failure") or s.summary.get("failure") or s.diagnostic or job.get("error"))}. '
              f'Предупреждение сохранения — {fmt(p.get("checkpointWarning"))}.', '']
    events = Counter()
    for row in s.rows('events.jsonl' if s.prefix+'events.jsonl' in s.files else 'live-events.jsonl'):
        events[row.get('type')] += 1
    lines += ['Наиболее частые типы событий от начала журнала до границы снимка (до восьми) — '
              +fmt(dict(events.most_common(8)) or None)+'. Последние события экономического среза (до пяти).', '']
    lines += table(['Тик','Тип','Участник','Причина'], [[e.get(k) for k in ('tick','type','actor','reason')]
                     for e in samples.get('recentEvents', [])[-5:]])
    warnings = []
    for name, (path, size, _) in s.files.items():
        if not name.endswith('.stderr.log'):
            continue
        with path.open('rb') as stderr:
            warnings.extend(clean(stderr.read(min(size, 2048)).decode('utf-8', 'replace')).splitlines()[:3])
    if warnings:
        lines += ['Начало stderr, до трёх строк и 2048 байт.', '', *[fmt(v) for v in warnings], '']
    lines += ['Полные доступные ряды и входы — в ZIP. Границы, контрольные суммы и исключения — manifest.json. '
              'Отсутствующие измерения старых версий не восстанавливались.', '',
              'Пробелы данных и исключения (первые 12) — '+fmt(dict(list(s.notes.items())[:12]) or 'не обнаружены')+'.']
    return '\n'.join(lines)+'\n'
