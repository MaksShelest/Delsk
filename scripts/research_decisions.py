"""Личная хронология по сохранённым решениям, не по кадрам мира."""
from functools import lru_cache
import gzip
import json

from research_decision_archive import NAME, MetadataStream
from research_actor import export_lines
from research_city_report import ident, load_json


@lru_cache(maxsize=4)
def core_results(path, _signature):
    results = {}
    for event in export_lines(path.parent, path.name):
        if event.get('type') in ('CommandAccepted', 'CommandRejected') and event.get('commandId'):
            results[ident(event.get('actorId')), event['commandId']] = dict(
                status=event['type'].removeprefix('Command'), tick=event['tick'],
                reason=event.get('reasonCode'), sequence=event.get('sequence'))
    return results


def signature(path):
    stat = path.stat()
    return stat.st_mtime_ns, stat.st_size


def action_row(row, results, index):
    choice = row.get('decision') or {}
    trace = choice.get('modelTrace') or row.get('trace')
    actor = ident(row.get('actor', row.get('actorId')))
    commands = [dict(id=command, result=results.get((actor, command))) for command in row.get('commandIds', ())]
    return dict(offset=index, tick=row.get('tick'), goal=choice.get('goal'), reason=choice.get('reason'),
                business=choice.get('business'),
                actions=[action.get('kind') for action in choice.get('actions', ())], commands=commands,
                decisionId=trace.get('decisionId') if trace else None,
                stage=trace.get('resolution') if trace else 'Algorithmic',
                modelReason=trace.get('reasonCode') if trace else None,
                voting=row.get('voting'))


def model_details(trace, folders):
    try:
        request = json.loads(trace.get('requestJson', 'null'))
    except (TypeError, ValueError):
        request = None
    request = request or {}
    transport = []
    for folder, cutoff in folders:
        for row in export_lines(folder, 'model-transcripts.jsonl'):
            if type(row.get('tick')) is not int or row['tick'] >= cutoff:
                continue
            if row.get('decisionId', (row.get('request') or {}).get('decisionId')) != trace['decisionId']:
                continue
            transport.append(dict(status=row.get('status'), sentAt=row.get('sentAt'), observedAt=row.get('observedAt'),
                                  model=row.get('model'), reply=row.get('reply')))
    response = trace.get('responseJson')
    if response is None:
        response = next((r['reply']['text'] for r in reversed(transport) if (r['reply'] or {}).get('text') is not None), None)
    evidence = trace.get('evidence') or {}
    options = request.get('options', [])
    proposed = next((option.get('goal') for option in options if option.get('id') == evidence.get('selectedOption')), None)
    explanation = None
    if evidence.get('parsed') is True and response:
        try:
            explanation = json.loads(response).get('reasonSummary')
        except (ValueError, AttributeError):
            pass
    return {k: v for k, v in trace.items() if k not in ('requestJson', 'responseJson')} | dict(
        prompt=request.get('prompt'), expiresTick=request.get('expiresTick'), options=options,
        response=response, explanation=explanation, proposedGoal=proposed, transport=transport)


def history(folder, actor, first=0, last=1_000_000, cursor=0, mode='', search='', detail=False, ancestors=()):
    if not (1 <= actor <= 16 and 0 <= first <= last <= 1_000_000 and 0 <= cursor < 2**40 and
            mode in ('', 'algorithmic', 'model', 'selected', 'applied', 'errors') and len(search) <= 200):
        raise ValueError('Недопустимый фильтр истории решений')
    names = ['decisions.jsonl', 'live-decisions.jsonl', 'model-decisions.jsonl']
    if (folder/'decisions-storage.json').is_file() and not (folder/'decisions-storage.json').is_symlink():
        names[1:1] = [NAME, 'decisions.jsonl.gz']
    source = next((folder/name for name in names if (folder/name).is_file() and not (folder/name).is_symlink()), None)
    if source is None:
        return dict(rows=[], nextCursor=0, hasMore=False, source=None)
    events = next((folder/name for name in ('events.jsonl', 'live-events.jsonl')
                   if (folder/name).is_file() and not (folder/name).is_symlink()), None)
    results = core_results(events, signature(events)) if events else {}
    rows = []
    search = search.casefold()
    open_stream = gzip.open if source.suffix == '.gz' else open
    indexed = source.name == NAME
    with (MetadataStream(source,actor,first,last,detail) if indexed else open_stream(source,'rb')) as stream:
        stream.seek(cursor)
        reached_end = False
        for _ in range(1 if detail else 1200):
            offset = stream.tell()
            if not indexed and offset-cursor >= 32 * 1024 * 1024:
                break
            raw = stream.readline()
            if not raw.endswith(b'\n'):
                break
            row = json.loads(raw)
            if str(ident(row.get('actor', row.get('actorId')))) != str(actor):
                continue
            if row['tick'] > last:
                reached_end = True
                break
            if row['tick'] < first:
                continue
            item = action_row(row, results, offset)
            stage = item['stage']
            trace = (row.get('decision') or {}).get('modelTrace') or row.get('trace')
            applied = stage == 'ModelResolved' and any((c['result'] or {}).get('status') == 'Accepted' for c in item['commands'])
            rejected = stage == 'FallbackResolved' or any((c['result'] or {}).get('status') == 'Rejected' for c in item['commands'])
            if ((mode == 'algorithmic' and stage != 'Algorithmic') or
                (mode == 'model' and stage == 'Algorithmic') or
                (mode == 'selected' and stage != 'ModelResolved') or
                (mode == 'applied' and not applied) or
                (mode == 'errors' and not rejected)):
                continue
            if search and search not in json.dumps([item, trace], ensure_ascii=False).casefold():
                continue
            if detail:
                choice = row.get('decision') or {}
                item.update(indexed=indexed, actionDetails=choice.get('actions', []), alternatives=choice.get('candidates'), feedback=row.get('feedback', []))
                scopes = (*reversed(ancestors), (folder, 1_000_001))
                item['model'] = model_details(trace, scopes) if trace else None
                item['candidateTrace'] = []
                for location, cutoff in scopes:
                    if row['tick'] >= cutoff:
                        continue
                    for candidate in export_lines(location, 'candidate-trace.jsonl'):
                        if candidate.get('tick') == row['tick'] and ident(candidate.get('actor')) == actor and candidate.get('stage') != 'ControllerTurn':
                            item['candidateTrace'].append({k: candidate.get(k) for k in ('stage','goal','reason','score')})
                            if len(item['candidateTrace']) == 50:
                                break
                return item
            rows.append(item)
            if len(rows) == 30:
                break
        more = not reached_end and raw.endswith(b'\n') and bool(stream.peek(1))
        position = stream.tell()
    if detail:
        raise ValueError('Запись решения отсутствует')
    index = folder/'candidate-trace-index.json'
    trace_index = None if index.is_symlink() else load_json(index)
    return dict(rows=rows, nextCursor=position, hasMore=more, source=source.name,
                trace=trace_index, resultsAvailable=events is not None)
