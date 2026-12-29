"""Снимок одной попытки. Читает только сохранённые результаты, без Runner и модели."""
import argparse
import base64
import copy
import csv
import errno
import gzip
import hashlib
import io
import json
import re
import tempfile
import uuid
import time
import zipfile
from datetime import datetime, timezone
from functools import lru_cache
from pathlib import Path
import zlib

from research_evidence import CORE_EVIDENCE, MAX_BYTES, MAX_FILES, digest_copy, valid_name
from research_lab import unique
from research_lab_launch import verified_attempt_commit

SECRET = re.compile(r'authorization|bearer\s+|api[-_ ]?key|(?:access|refresh|auth|secret|lab)[-_ ]?token|'
                    r'\btoken\b\s*["\']?\s*[:=]|password|secret|\bsk-[a-zA-Z0-9_-]{12,}|://[^/\s]+@', re.I)
LIVE = {'strategy.jsonl','resources.json', 'executor-requests.jsonl', 'resolved-settings.json', 'resolved-model.json', 'world-scenario.json', 'world-frames.jsonl', 'world-index.jsonl',
        'economy-samples.jsonl', 'commerce.jsonl', 'live-events.jsonl', 'live-decisions.jsonl', 'model-transcripts.jsonl',
        'performance.jsonl', 'candidate-trace.jsonl', 'decision-journal.jsonl', 'decision-journal.open.jsonl'}
REQUIRED = ('resolved-settings.json', 'manifest.json', 'summary.json', 'economy-samples.jsonl',
            'performance.jsonl', 'agents.csv', 'metrics.csv', 'commands.jsonl', 'events.jsonl')
REDACTED = '[скрыто]'
LIMIT = 128 * 1024**2


def hidden(key):
    return bool(SECRET.search(key)) or key.lower().endswith(('token', 'headers', 'cookie')) or key.lower() == 'key'


# У сотен тысяч строк журнала одни и те же короткие имена столбцов.
# Значения и длинные произвольные ключи проверяем без кэша.
cached_hidden = lru_cache(maxsize=1024)(hidden)


def clean(value):
    if isinstance(value, dict):
        # У свежих счётчиков fullEconomy номера участников целые. После
        # чтения queue.json они уже строки. Не теряем значения при коллизии.
        result = {}
        for key, item in value.items():
            if type(key) is int:
                key = str(key)
            if (cached_hidden if len(key) <= 64 else hidden)(key):
                continue
            if key in result:
                raise ValueError('Повтор идентификатора в метаданных снимка')
            result[key] = clean(item)
        return result
    if isinstance(value, list):
        return [clean(item) for item in value]
    if isinstance(value, str) and (SECRET.search(value) or re.search(r'(?i)\bheaders?["\\ ]*:', value)):
        return REDACTED
    if isinstance(value, str) and value.startswith(('{"', '[{')) and 'token' in value.lower():
        try:
            nested = json.loads(value)
            if clean(nested) != nested:
                return REDACTED
        except ValueError:
            pass
    return value


def encoded(value):
    return json.dumps(value, ensure_ascii=False, allow_nan=False, separators=(',', ':')).encode()


class InvalidSelection(ValueError):
    pass


def diagnostic(stage, error, name=None):
    # В str(error), аргументах исключения и строках исходных данных могут
    # оказаться ключ, текст запроса или абсолютный путь. Сохраняем только место.
    result = dict(stage=stage, exception=type(error).__name__)
    if name and valid_name(name) and not SECRET.search(name) and re.fullmatch(r'[\w./ -]{1,240}', name):
        result['file'] = name
    if isinstance(error, json.JSONDecodeError):
        result.update(line=error.lineno, column=error.colno)
    if isinstance(error, OSError):
        result['errno'] = error.errno
    trace = error.__traceback__
    while trace:
        code = trace.tb_frame.f_code
        module = Path(code.co_filename).name
        if module.startswith('research_'):
            result['location'] = f'{module}:{code.co_name}:{trace.tb_lineno}'
        trace = trace.tb_next
    return result


def series_progress(jobs):
    successful = sum(item.get('status') in ('succeeded', 'completed') for item in jobs)
    terminal = successful + sum(item.get('status') in ('cancelled', 'failed', 'timeout', 'interrupted') for item in jobs)
    complete = bool(jobs) and len(jobs) == successful
    status = ('completed' if complete else 'finished-with-errors' if terminal == len(jobs)
              else 'running' if any(item.get('status') in ('running', 'paused') for item in jobs) else 'queued')
    return dict(planned=len(jobs), finished=terminal, succeeded=successful, complete=complete, status=status)


def required_files(job, plan, resumed):
    if 'hiring' in job:
        return {'hiring-summary.json', 'hiring-journal.jsonl'}
    # Старые серии без явного протокола проверяются по прежнему минимальному набору.
    if job.get('recording') is None and 'recordWorld' not in job:
        return set(REQUIRED)
    names = set(CORE_EVIDENCE) | {'metrics.csv'}
    # Дополнительные проекции могут отсутствовать у старой карты. Если
    # они были выгружены для этой попытки, пропажу учитываем при упаковке.
    names.update(name for name in ('fleet.json', 'development.json', 'roads.json')
                 if name in (job.get('artifacts') or []))
    if plan.get('ordinaryNpcCount') is not None and not resumed:
        names.add('resolved-settings.json')
    if job.get('profile'):
        return names | {'profile.json'}
    names.add('performance.jsonl')
    if job.get('economySample') or job.get('recording') in ('normal', 'detailed') or 'measurementTick' in job:
        names.add('economy-samples.jsonl')
    if job.get('recording') in ('normal', 'detailed'):
        names.add('economy-diagnostics.json')
    if job.get('recordWorld') or job.get('recording') == 'detailed':
        names.update(('world-frames.jsonl', 'world-index.jsonl', 'world-scenario.json', 'decisions.jsonl'))
    if 'measurementTick' in job:
        names.add('measurement.json')
    if job.get('decisionJournal') in ('strategic','extended'):
        names.add('decision-journal.jsonl')
    if 'candidateTrace' in job:
        names.update(('candidate-trace.jsonl', 'candidate-trace-index.json'))
    return names


def selection(lab, key, job, attempt):
    with lab.lock:
        try:
            lab.views.attempt(key, job, attempt)
            folder = lab.views.folder(key)
        except (ValueError, TypeError) as error:
            raise InvalidSelection from error
        series = lab.views.series(key)
        item = next(j for j in series['jobs'] if j['id'] == job)
        meta = copy.deepcopy({k: series.get(k) for k in ('id', 'commit', 'commitVerified', 'build', 'binaries', 'plan', 'inputs')})
        meta['seriesProgress'] = series_progress(series['jobs'])
        meta['job'] = copy.deepcopy(item)
    return folder, meta, int(attempt)


def capture(lab, key, job, attempt):
    return Snapshot(*selection(lab, key, job, attempt))


class Snapshot:
    def __init__(self, folder, meta, attempt):
        self.folder = folder.resolve()
        if type(attempt) is not int or not 1 <= attempt <= meta['job']['attempt']:
            raise InvalidSelection
        # Отбрасываем поля других попыток до обхода и проверки метаданных.
        job = meta['job'].copy()
        current = attempt == job['attempt']
        if not current:
            for field in ('metrics', 'result', 'error', 'command', 'check', 'logs', 'artifacts',
                          'modelStudyResult', 'resumeAttempt', 'progress', 'budgetSource'):
                job.pop(field, None)
        for field in ('attemptOrigins', 'attemptStartTicks', 'diagnostics'):
            if field in job:
                job[field] = {k:v for k,v in job[field].items() if str(k) == str(attempt)}
        self.meta = clean(meta | dict(job=job))
        self.job = job = self.meta['job']
        self.attempt = attempt
        self.prefix = f"runs/{job['id']}/{attempt}/"
        self.root = self.folder / self.prefix
        if not valid_name(self.prefix.rstrip('/')) or self.root.resolve() != self.root:
            raise InvalidSelection
        self.live = current and job['status'] in ('running', 'paused')
        self.notes = {}
        self.issues = {}
        self.report_state = 'pending'
        self.analysis = None
        self.files = {}
        self.index = {}
        self.progress = self.read('run-progress.json', boundary=False) or self.read('progress.json', boundary=False)
        self.summary = {} if self.live else self.read('summary.json', boundary=False)
        self.diagnostic = job.get('diagnostics', {}).get(str(attempt), {})
        self.tick = self.progress.get('lastCompletedTick', self.progress.get('tick',
                     self.summary.get('tick', self.diagnostic.get('tick'))))
        self.start = self.progress.get('startTick', job.get('attemptStartTicks', {}).get(str(attempt)))
        self.status = job['status'] if current else self.summary.get('status', self.diagnostic.get('status', 'unknown'))
        if not current and self.diagnostic.get('kind') == 'timeout':
            self.status = 'timeout'
        if not current:
            job.update(attempt=attempt, status=self.status)
        if self.live and self.progress.get('status') == 'paused':
            self.status = 'paused'
        finished = self.status in ('succeeded', 'completed', 'timeout', 'failed', 'cancelled', 'interrupted')
        complete = (self.status in ('succeeded', 'completed') and self.summary.get('status') in (None, 'succeeded', 'completed')
                    and self.summary.get('tick', self.tick) == self.tick
                    and ('hiring' in job or self.tick is not None and self.tick == job.get('ticks')))
        mode = self.summary.get('researchMode', self.progress.get('researchMode', job.get('researchMode', 'scientific')))
        self.info = dict(researchMode=mode, perTickHashes=mode == 'scientific', version=1, snapshotId=uuid.uuid4().hex, observedUtc=datetime.now(timezone.utc).isoformat(),
                         series=meta['id'], job=job['id'], attempt=attempt, status=self.status, startTick=self.start,
                         attemptFinished=finished, attemptComplete=complete, seriesProgress=self.meta.get('seriesProgress'),
                         tick=self.tick, target=job.get('ticks'), seed=job.get('seed'),
                         heartbeat=self.progress.get('heartbeatAt'), rules=self.progress.get('rulesVersion'),
                         configHash=self.progress.get('configHash'), heartbeatVersion=self.progress.get('version'))
        self.freeze()
        passport = self.read('resources.json')
        commit = verified_attempt_commit(passport, self.read('manifest.json'))
        self.info.update(commit=commit, commitVerified=commit is not None,
                         commitDirty=passport.get('commitDirty'),
                         build=passport.get('build') if isinstance(passport.get('build'), dict) else None)
        if self.summary and self.tick is not None and self.summary.get('tick') != self.tick:
            self.record(self.prefix+'summary.json', 'тик сводки не совпадает с границей снимка', ValueError())
        if self.status in ('succeeded', 'completed') and not complete:
            self.record(self.prefix+'summary.json', 'итог не соответствует завершению задания', ValueError())
        resumed = job.get('attemptOrigins', {}).get(str(attempt)) or job.get('resumeAttempt') or self.start
        expected = required_files(job, self.meta.get('plan') or {}, resumed)
        if not self.live:
            closed = self.read('export-complete.json')
            archived = (self.meta.get('build') and 'hiring' not in job and not job.get('profile') and
                        (job.get('recordWorld') is False or job.get('recording') in ('normal', 'brief')))
            from research_decision_archive import NAME
            if (archived or closed.get('controllerHistory') in ('decisions.jsonl.gz',NAME)
                    or 'decisions-storage.json' in (job.get('artifacts') or []) or self.prefix+'decisions-storage.json' in self.files
                    or self.prefix+'decisions.jsonl.gz' in self.files or '--compress-controller-turns' in (job.get('command') or [])):
                history = NAME if job.get('indexedHistory') or closed.get('controllerHistory') == NAME else 'decisions.jsonl.gz'
                expected.update(('decisions-storage.json',history,'export-complete.json'))
                if closed and history == NAME and closed.get('controllerHistory') != NAME:
                    self.record(self.prefix+'export-complete.json','не совпал формат решений',ValueError())
                if closed and (closed.get('complete') is not True or closed.get('tick') != self.tick):
                    self.record(self.prefix+'export-complete.json', 'не подтверждена граница архива', ValueError())
        self.required = {self.prefix+name for name in expected}
        self.missing = sorted(name for name in expected if self.prefix+name not in self.files)
        for name in self.missing:
            self.notes.setdefault(self.prefix + name, 'файл отсутствует или ещё записывается')
        optional = {'resources.json'}
        if current and not self.live:
            optional.update(n for n in job.get('artifacts', []) if isinstance(n, str) and
                            re.fullmatch(r'[\w.-]+\.(?:jsonl?|csv)', n) and not SECRET.search(n))
        if job.get('strategy') and job.get('mode')=='hybrid':
            optional.update(('strategy-summary.json','strategy.jsonl','resolved-model.json'))
        elif job.get('mode') == 'hybrid':
            optional.update(('model-study.json', 'model-decisions.jsonl', 'model-transcripts.jsonl'))
        self.optional_missing = sorted(n for n in optional if n not in expected and self.prefix+n not in self.files
                                       and n not in ('run-progress.json', 'progress.json'))
        if 'hiring' not in job and not job.get('profile'):
            self.required.add(self.prefix+'run-progress.json')
        if not self.progress and self.prefix+'run-progress.json' in self.required:
            if not (self.root/'run-progress.json').is_file():
                self.missing.append('run-progress.json')
            self.notes.setdefault(self.prefix+'run-progress.json', 'нет heartbeat')
        if self.tick is None and 'hiring' not in job:
            self.notes['tick'] = 'не удалось установить завершённый тик'

    def record(self, name, reason, error):
        self.notes[name] = reason
        if name not in self.issues and len(self.issues) < 16:
            stage = 'read' if isinstance(error, OSError) and not isinstance(error, gzip.BadGzipFile) else 'format'
            if isinstance(error, Filtered):
                stage = 'filtered'
            self.issues[name] = diagnostic(stage, error, name) | dict(reason=reason)

    def availability(self):
        if self.live:
            state = 'partial'
        elif not self.root.is_dir():
            state = 'noDirectory'
        elif not self.progress and not any(n.startswith(self.prefix) and n[len(self.prefix):] not in
                                           ('resources.json', 'control.json', 'run-budget.json') for n in self.files):
            state = 'missing'
        elif self.missing or self.required.intersection(self.notes) or 'tick' in self.notes:
            state = 'partial'
        else:
            state = 'saved'
        return dict(dataState=state, missing=self.missing, optionalMissing=self.optional_missing,
                    reportState=self.report_state, issues=list(self.issues.values()))

    def markdown(self):
        # Отказ представления не лишает исследователя исходных данных.
        try:
            from research_analysis_report import report
            text = report(self)
            if not text.strip():
                raise ValueError()
            text.encode('utf-8')
        except Exception as error:
            self.report_state = 'failed'
            self.notes['report.md'] = 'не удалось сформировать Markdown'
            self.issues['report.md'] = diagnostic('report', error)
            return None
        self.report_state = 'ready'
        return text

    def freeze(self):
        # Точки восстановления лежат рядом с попыткой. Для продолжения берём
        # также исходную точку, не подмешивая сводки других попыток.
        origin = self.job.get('attemptOrigins', {}).get(str(self.attempt))
        for number in {self.attempt, origin}:
            if not isinstance(number, int):
                continue
            for suffix in ('-world.save.json', '-world.save.json.bak', '-new-game.json'):
                path = self.root.with_name(str(number)+suffix)
                if not path.is_file() or path.resolve() != path:
                    continue
                name = path.relative_to(self.folder).as_posix()
                if self.live and number == self.attempt:
                    self.notes[name] = 'изменяемый файл до закрытия попытки'
                else:
                    stat = path.stat()
                    self.files[name] = (path, stat.st_size, stat.st_ino)
            if not self.live or number != self.attempt:
                for path in self.root.parent.glob(str(number)+'-world.save.json.economy-t*.json'):
                    if (path.resolve() == path and path.is_file() and
                            re.fullmatch(r'\d+-world\.save\.json\.economy-t\d+\.json', path.name)):
                        stat = path.stat()
                        self.files[path.relative_to(self.folder).as_posix()] = (path, stat.st_size, stat.st_ino)
        for base in (self.root, self.folder/'inputs', self.folder/'checks'):
            if not base.is_dir() or base.resolve() != base:
                continue
            for path in sorted(base.rglob('*')):
                name = path.relative_to(self.folder).as_posix()
                if base.name == 'checks' and not path.name.startswith(f"{self.job['id']}-a{self.attempt}."):
                    continue
                if path.resolve() != path or not valid_name(name) or SECRET.search(name):
                    self.notes['unsafe'] = 'ссылка или недопустимое имя'
                    continue
                if not path.is_file() or path.name in ('run-progress.json', 'progress.json'):
                    continue
                reason = None
                if self.live and base != self.folder/'inputs' and (base != self.root or path.name not in LIVE):
                    reason = 'изменяемый файл до закрытия попытки'
                elif path.suffix not in ('.json', '.jsonl', '.log', '.csv') and path.name not in ('decisions.jsonl.gz','decisions.dag.zip'):
                    reason = 'неподдерживаемый формат'
                if reason:
                    self.notes[name] = reason
                    continue
                stat = path.stat()
                self.files[name] = (path, stat.st_size, stat.st_ino)

    def open_frozen(self, name):
        path, size, inode = self.files[name]
        stat = path.stat()
        if path.resolve() != path or stat.st_ino != inode or stat.st_size != size:
            raise Excluded('файл изменился после фиксации границы')
        return path.open('rb')

    def read(self, name, boundary=True, *, base=None, limit=LIMIT, nullable=False):
        relative = (self.prefix if base is None else base) + name
        if boundary and relative not in self.files:
            return {}
        path = self.folder/relative
        try:
            if path.resolve() != path:
                raise Excluded('недопустимая ссылка')
            stat = path.stat()
            if stat.st_size > limit:
                raise Excluded('превышен лимит чтения JSON')
            with (self.open_frozen(relative) if boundary else path.open('rb')) as stream:
                value = clean(json.load(stream, object_pairs_hook=unique))
            if nullable and value is None:
                return {}
            if not isinstance(value, dict) or any(value.get(k) is not None and type(value[k]) is not int
                                                 for k in ('tick', 'lastCompletedTick', 'startTick')):
                raise ValueError()
            return value
        except FileNotFoundError as error:
            if boundary:
                self.record(relative, 'файл исчез после фиксации границы', error)
        except Excluded as error:
            self.record(relative, str(error), error)
        except (ValueError, OSError, RecursionError) as error:
            self.record(relative, 'файл недоступен для чтения' if isinstance(error, OSError) else 'повреждён JSON', error)
        return {}

    def records(self, name, stats):
        path, size, inode = self.files[name]
        with path.open('rb') as stream:
            if path.resolve() != path or path.stat().st_ino != inode:
                raise Excluded('файл заменён после фиксации границы')
            while stream.tell() < size:
                raw = stream.readline(min(size - stream.tell(), LIMIT))
                if not raw or len(raw) >= LIMIT or not raw.endswith(b'\n'):
                    self.record(name, 'пропущен неполный или слишком большой хвост', ValueError())
                    break
                try:
                    row = json.loads(raw, object_pairs_hook=unique)
                    tick = row.get('tick', row.get('submittedAtTick'))
                    if path.name in ('decision-journal.jsonl','decision-journal.open.jsonl'):
                        tick = row['lastTick']
                    if tick is not None and type(tick) is not int:
                        raise ValueError()
                    if path.name=='commerce.jsonl' and tick is None and row.get('version')==1 and 'roster' in row:
                        tick=0
                    if self.live and (tick is None or self.tick is None):
                        self.notes[name] = 'нет границы тика'
                        continue
                    if tick is not None and self.tick is not None and tick > self.tick:
                        stats['afterCut'] = stats.get('afterCut', 0) + 1
                        continue
                    if path.name == 'performance.jsonl' and row['elapsedSeconds'] > self.progress.get('elapsedSeconds', float('inf')):
                        continue
                    if tick is not None:
                        stats.update(first=min(stats.get('first', tick), tick), last=max(stats.get('last', tick), tick))
                    stats['rows'] = stats.get('rows', 0) + 1
                except (TypeError, ValueError, AttributeError, KeyError, RecursionError) as error:
                    self.record(name, 'пропущена некорректная запись', error)
                    continue
                if stats['rows'] % 2048 == 0 and hasattr(self, 'export_count'):
                    self.export_count(2048)
                yield row, raw

    def rows(self, name):
        if self.prefix + name in self.files:
            try:
                for row, _ in self.records(self.prefix + name, {}):
                    yield clean(row)
            except (OSError, Excluded) as error:
                self.record(self.prefix+name, 'журнал недоступен или заменён', error)

    def package(self, stream):
        started = time.monotonic()
        progress = getattr(self, 'export_progress', lambda stage: None)
        progress('Формирование статистики')
        text = self.markdown()
        if text and hasattr(self, 'publish_report'):
            self.publish_report(text)
        progress('Упаковка архива')
        report_ms = (time.monotonic()-started)*1000
        with zipfile.ZipFile(stream, 'w', zipfile.ZIP_DEFLATED, compresslevel=3) as archive:
            def add(name, source, **stats):
                size = source.seek(0, 2)
                if size > self.remaining:
                    self.notes[name] = 'превышен лимит пакета 2 ГиБ'
                    return
                source.seek(0)
                try:
                    target = zipfile.ZipInfo(name) if name.endswith(('.gz','.dag.zip')) else name
                    with archive.open(target, 'w', force_zip64=True) as dst:
                        self.index[name] = stats | digest_copy(source, dst, self.remaining)
                except (OSError, ValueError) as error:
                    # Отказ записи ZIP нельзя принять за пропуск исходного файла.
                    raise PackageError(name) from error
                self.remaining -= size
            self.remaining = MAX_BYTES
            if text is not None:
                add('report.md', io.BytesIO(text.encode()))
            if self.analysis is not None:
                add('analysis.json', io.BytesIO(encoded(clean(self.analysis))))
            add('selection.json', io.BytesIO(encoded(self.meta)))
            if self.progress:
                add(self.prefix+'run-progress.json', io.BytesIO(encoded(self.progress)))
            for name in sorted(self.files, key=lambda n: (n not in self.required, n.endswith('.gz'), self.files[n][1])):
                path, size, inode = self.files[name]
                if hasattr(self, 'export_count'):
                    self.export_count(0, files=1)
                if size > self.remaining or len(self.index) >= MAX_FILES:
                    self.notes[name] = 'лимит 2 ГиБ или 40000 файлов'
                    continue
                stats = dict(sourceBoundaryBytes=size)
                try:
                    if path.resolve() != path or path.stat().st_ino != inode:
                        raise Excluded('файл заменён после фиксации границы')
                    if path.suffix in ('.json', '.bak') and path.stat().st_size != size:
                        raise Excluded('размер файла изменился после фиксации границы')
                    with tempfile.SpooledTemporaryFile(max_size=2**20) as temp:
                        if path.suffix == '.jsonl':
                            stats['rows'] = 0
                            for row, raw in self.records(name, stats):
                                safe = clean(row)
                                if safe != row:
                                    raw = encoded(safe) + b'\n'
                                    stats['redacted'] = True
                                temp.write(raw)
                        elif path.suffix in ('.json', '.bak'):
                            if size > LIMIT:
                                self.notes[name] = 'JSON больше 128 МиБ'
                                continue
                            raw = path.read_bytes()
                            value = json.loads(raw, object_pairs_hook=unique)
                            if isinstance(value, dict):
                                stats['version'] = clean(value.get('version', value.get('schemaVersion')))
                                tick = value.get('tick')
                                if isinstance(tick, int) and self.tick is not None and tick > self.tick:
                                    self.notes[name] = 'после границы снимка'
                                    continue
                                if 'payloadJson' in value:
                                    if value.get('formatVersion') == 4:
                                        from research_checkpoint import pages, unpack
                                        parts = None
                                        if re.fullmatch(r'\d+-world\.save\.json(\.bak)?',path.name):
                                            parts = path.with_name(path.name.removesuffix('.bak')+'.parts')
                                        external = {}
                                        tail = b''
                                        for part, packed, length in pages(value,parts):
                                            data = tail + unpack(packed,length)
                                            check_stream(io.BytesIO(data))
                                            tail = data[-128:]
                                            if part:
                                                external[part.relative_to(self.folder).as_posix()] = packed
                                        needed = {k:v for k,v in external.items() if k not in self.index}
                                        if (sum(map(len,needed.values())) + size > self.remaining
                                                or len(needed)+len(self.index) >= MAX_FILES):
                                            raise Excluded('недостаточно места для комплекта восстановления')
                                        for filename, block in needed.items():
                                            add(filename,io.BytesIO(block))
                                        stats['version'] = 4
                                    else:
                                        verify_payload(value)
                            safe = clean(value)
                            if safe != value and isinstance(value,dict) and 'payloadJson' in value:
                                raise Filtered('фильтр не допускает изменение сохранения')
                            if safe != value:
                                stats['redacted'] = True
                                raw = encoded(safe)
                            temp.write(raw)
                        elif path.name == 'decisions.dag.zip':
                            if self.prefix+'export-complete.json' in self.issues:
                                raise Excluded('не подтверждена граница архива')
                            with path.open('rb') as source:
                                if digest_copy(source,temp,size)['bytes'] != size:
                                    raise Excluded('изменился размер архива')
                            verify_index(temp,self.read('decisions-storage.json'),self.read('export-complete.json'))
                        elif path.suffix == '.gz':
                            if self.prefix+'export-complete.json' in self.issues:
                                raise Excluded('не подтверждена граница архива')
                            with path.open('rb') as source:
                                if digest_copy(source, temp, size)['bytes'] != size:
                                    raise Excluded('изменился размер архива')
                            temp.seek(0)
                            with gzip.GzipFile(fileobj=temp, mode='rb') as data:
                                length, digest = check_stream(data)
                            if self.prefix+'decisions-storage.json' in self.files:
                                storage = self.read('decisions-storage.json')
                                if (storage.get('sha256') != digest or storage.get('uncompressedBytes') != length
                                        or storage.get('compressedBytes') != size):
                                    raise Excluded('размер или SHA-256 не совпадает с decisions-storage.json')
                        else:
                            with path.open('rb') as source:
                                for i, raw in enumerate(source):
                                    if source.tell() > size:
                                        break
                                    line = raw.decode('utf-8-sig')
                                    if SECRET.search(line):
                                        stats['redacted'] = True
                                        continue
                                    if path.suffix == '.csv' and i:
                                        cell = next(csv.reader([line]))[0]
                                        if cell.isdigit():
                                            tick = int(cell)
                                            if self.tick is not None and tick > self.tick:
                                                continue
                                            stats.update(first=min(stats.get('first', tick), tick), last=max(stats.get('last', tick), tick))
                                    temp.write(raw)
                        add(name, temp, **stats)
                except Excluded as error:
                    self.record(name, str(error), error)
                except (gzip.BadGzipFile, EOFError, zlib.error) as error:
                    self.record(name, 'не удалось распаковать gzip или проверить его CRC', error)
                except (UnicodeError, json.JSONDecodeError) as error:
                    self.record(name, 'не удалось прочитать текст или JSON', error)
                except OSError as error:
                    if error.errno == errno.ENOSPC:
                        raise PackageError(name) from error
                    self.record(name, 'файл недоступен для чтения', error)
                except (ValueError, IndexError, KeyError, TypeError, zipfile.BadZipFile, csv.Error, RecursionError) as error:
                    self.record(name, 'ошибка формата или превышен лимит чтения', error)
            # Необязательные журналы и пропущенные служебные файлы видны в excluded.
            # Предупреждение о результате опыта не делает пакет данных неполным.
            unavailable = sorted(self.required.difference(self.index) | self.required.intersection(self.notes))
            self.incomplete = bool(unavailable) or 'report.md' not in self.index or self.availability()['dataState'] != 'saved'
            archive.writestr('manifest.json', encoded(self.info | self.availability() | dict(
                files=self.index, excluded=self.notes, incomplete=self.incomplete,
                packageState='partial' if self.incomplete else 'complete', required=sorted(self.required), unavailable=unavailable,
                reportMs=report_ms, packagingThroughDataMs=(time.monotonic()-started)*1000,
                scope='One attempt. JSONL through tick, complete lines only. Telemetry at heartbeat. Original file hashes apply before redaction.')))
        return stream.tell()


def economic_package(s, stream, progress=lambda stage: None):
    """Фиксированная граница Snapshot. В ZIP попадают только аналитические таблицы."""
    from collections import defaultdict
    started = time.monotonic()
    progress('Чтение результатов')
    source = s.read('manifest.json')
    settings = s.read('resolved-settings.json')
    plan = s.meta.get('plan') or {}
    config = {k: settings[k] for k in ('seed', 'horizon', 'startingSpecializationRoster', 'population',
                                        'labor', 'economy','economyProfileId','effectiveEconomy','entrepreneurFlags','migration','decisionJournal','cityPolicy','startingCartMinor',
                                        'movementModel','movementSpeedMultiplier') if k in settings}
    config['provenance']=dict(commit=s.info['commit'] or 'unverified',commitDirty=s.info.get('commitDirty'),
                              commitVerified=s.info['commitVerified'])
    if not config.get('economy'):
        config['economy'] = s.read('economy-profile.json') or s.read(
            str(s.job.get('arm'))+'/economy.json', base='inputs/')
    config['simulation'] = {k: source[k] for k in ('scenarioId','seed','mapId','newGame','economyProfileId',
                             'participantCount','difficulty','tickSeconds','rulesVersion','configHash','commit','runtimeVersion',
                             'developerBuild','schemaVersion','researchModified','researchElectionContinuation',
                             'cleanComparisonEligible','npcCount','script','timingPolicy','researchMode','perTickHashes') if k in source}
    config['design'] = {k: plan[k] for k in ('economy','design','factors','ordinaryMap','ordinaryDifficulty',
                         'researchMode','ordinaryNpcCount','opening','electionPolicy','generations','marketStyles','commerce','movementSpeedMultiplier') if k in plan}
    from research_catalog import policy_label, strategy_roles
    applied = s.read('resolved-model.json')
    roles = strategy_roles(applied)
    config['controllers'] = []
    for c in settings.get('controllers', []):
        if not isinstance(c, dict) or not isinstance(c.get('state', {}), dict):
            continue
        actor_settings = (c.get('state') or {}).get('settings')
        actor = c.get('actorId') or (actor_settings or {}).get('actorId')
        config['controllers'].append(dict(kind=c.get('kind'), policy=policy_label(c.get('kind'),roles.get(str(actor))),
                                          version=c.get('version'), actor=actor, settings=actor_settings))
    progress('Формирование статистики')
    from research_operating import SALES, operating_rows
    from research_windows import boundaries, businesses, cycle_payments, export_windows, performance_windows, treasury
    from research_diary_export import Evidence, report as diary_report
    s.diary = Evidence()
    s.economic_events = economic_events = defaultdict(int)
    milestones = defaultdict(dict)
    groups = defaultdict(lambda: dict(events=0, units=0, minor=0))
    counted_deliveries = set()
    paid = defaultdict(lambda: dict(units=0, minor=0, deals=0))
    kinds = {'ShopPurchase','ShopRevenue','GoodsCollected','ResidentPurchase','DurablePurchase','MunicipalFood','PurchaseCollected',
             'DeliveryReceived','ConsumerImport','DurableImport','ImportPurchased','CapitalSaleSettled','ShelfReplenished','SupplyReordered',
             'BuildingUpgraded','VehiclePurchased','BuildingConstructed','EquipmentPurchased','PlotPurchased',
             'RouteStop','RouteCompleted','RouteLoaded','RouteUnloaded','RouteWages','LogisticsWagesPaid',
             'RecurringRoute','UrgentDispatch','RouteSold','RouteConfigured','RouteCancelled','ShelfSale','DemandChanged','ShelfChanged','SupplyPolicySet',
             'MaintenanceUsed','BoxesUsed','MaintenanceDue','RouteReview','ResourcePurchased','HandcartPurchased','ParcelPurchased','WorkshopOutfitted','EquipmentUpgraded'}

    from research_pickup import PickupAudit
    s.pickup=PickupAudit()

    def measure(row, actor):
        s.pickup.event(row, actor)
        s.diary.event(row, actor)
        kind = row.get('type')
        if (kind not in kinds and kind not in SALES and kind != 'ProductionCompleted') or type(row.get('tick')) is not int:
            return
        window = max(0, (row['tick']-1)//100)*100
        item = row.get('itemId')
        units, money = row.get('quantity', 0), row.get('amountMinor', 0)
        if not isinstance(item, str) or type(units) is not int or type(money) is not int:
            return
        if money>0 and actor:
            if kind in SALES:
                milestones[window,actor]['ownerLastSale'] = row['tick']
            if kind in ('ImportPurchased','ShopPurchase'):
                milestones[window,actor]['ownerLastPurchase'] = row['tick']
            if kind.endswith(('Upgraded','Constructed','Outfitted','Purchased')) and kind not in ('ImportPurchased','ProvincialOutputPurchased'):
                milestones[window,actor]['ownerLastInvestment'] = row['tick']
        if not getattr(s,'trade_receipts',None) and (kind in SALES or kind in ('ProductionCompleted','BoxesUsed','MaintenanceUsed')):
            economic_events[window,actor,kind,item] += units
        if kind not in kinds:
            return
        entity = row.get('entityId') if kind.startswith(('Route','Shelf','Maintenance','Boxes')) else None
        if kind in ('ShopPurchase','ShopRevenue') and str(row.get('reasonCode')).isdigit():
            entity = int(row['reasonCode'])
        g = groups[window,actor,kind,item,entity]
        g['events'] += 1
        g['units'] += units
        g['minor'] += money
        if kind == 'GoodsCollected' and str(row.get('reasonCode')).isdigit():
            g['unitWaitTicks'] = g.get('unitWaitTicks', 0) + units * int(row['reasonCode'])
        if kind in ('ShopPurchase','PurchaseCollected','DeliveryReceived','CapitalSaleSettled',
                    'ResidentPurchase','DurablePurchase','ConsumerImport','DurableImport','ImportPurchased') and units and money:
            p = paid[window,item,kind]
            first = True
            if kind=='DeliveryReceived' and row.get('entityId') is not None:
                first = row['entityId'] not in counted_deliveries
                counted_deliveries.add(row['entityId'])
            p.update(units=p['units']+units, minor=p['minor']+money, deals=p['deals']+int(first),
                     low=min(money/units,p.get('low',money/units)), high=max(money/units,p.get('high',0)))

    # Общий с отчётом проход по журналу. Сами строки событий не сохраняются.
    s.measure_economy = measure
    s.export_progress = progress
    text = s.markdown()
    if text and hasattr(s, 'publish_report'):
        s.publish_report(text)
    analysis = s.analysis or dict(tick=s.tick, unavailable='Нет полной сводки')
    if not text:
        text = f"# Экономический снимок · t{s.tick}\n\nЧасть данных недоступна. См. diagnostics.json.\n"
    text = text.split('В ZIP файл /manifest.json')[0].rstrip() + '\n\nОграничения снимка указаны в diagnostics.json.\n'
    diag = s.read('economy-diagnostics.json')
    if diag and (diag.get('tick') != s.tick or s.summary.get('stateHash') and
                 diag.get('stateHash') != s.summary['stateHash']):
        s.record(s.prefix+'economy-diagnostics.json','Другая граница или хеш мира', ValueError())
        diag = {}
    cycles=(diag.get('routeCycles') or [])+(diag.get('openCycles') or [])
    closed=cycle_payments(cycles)
    for (window,actor,kind,item,entity),g in groups.items():
        if kind in ('RouteConfigured','RouteStop','RecurringRoute','RouteCancelled','UrgentDispatch'):
            g.update(units=None,minor=None)
        if kind=='RouteCompleted':
            # quantity в событии — порядковый номер, amountMinor не включает последний тик.
            actual=closed.get((window,actor,entity))
            valid=actual and actual['events']==g['events'] and not actual['partial']
            for field in ('units','minor'):
                g[field]=actual[field] if valid else None
    progress('Упаковка архива')
    tables = {}
    with zipfile.ZipFile(stream, 'w', zipfile.ZIP_DEFLATED, compresslevel=5) as z:
        def data(name, value):
            z.writestr(name, json.dumps(clean(value), ensure_ascii=False, separators=(',',':'), allow_nan=False))

        def table(name, rows, columns=None):
            if columns is None:
                rows = list(rows)
                columns = list(dict.fromkeys(k for row in rows for k in row))
            count = 0

            def scalar(x):
                if isinstance(x, (list, dict)):
                    return json.dumps(x, ensure_ascii=False, separators=(',',':'))
                if isinstance(x, str) and x.lstrip().startswith(('=', '+', '-', '@')):
                    return "'"+x
                return x
            if columns:
                with z.open(name+'.csv', 'w') as dest, io.TextIOWrapper(dest, encoding='utf-8-sig', newline='') as out:
                    writer = csv.writer(out)
                    writer.writerow(columns)
                    for row in rows:
                        writer.writerow([scalar(row.get(k)) for k in columns])
                        count += 1
            tables[name] = count or None
            if hasattr(s, 'export_count'):
                s.export_count(0, files=1)

        z.writestr('report.md', text)
        if model:=analysis.get('cityEconomy'):
            config['appliedCity']=model['settings']
            data('city-economy.json',model)
            table('households',[dict(**model['settings'],**model['income'],taxTotal=model['taxTotal'],
                enterprisePaid=model['enterprisePaid'],treasury=model['treasury'],taxBySource=model['taxBySource'])])
            if experiment:=model.get('experiment'):
                if trade:=experiment.get('commerce'):
                    table('city-turnover',[dict(channel=k,**v) for k,v in trade['turnover'].items()])
                    for key,rows in trade.items():
                        if isinstance(rows,list) and rows:
                            table('city-'+key,rows)
                for name,rows in experiment.items():
                    if isinstance(rows,list) and rows:
                        table('city-'+name,rows)
            if model['categories']:
                table('household-categories',model['categories'])
                table('household-goods',model['items'])
                table('competition',[model['competition']])
                table('seller-pairs',model['pairs'])
                for key,name in [('consumerMarket','consumer-market'),('signals','consumer-signals'),
                                 ('businesses','entrepreneurs'),('receipts','seller-goods')]:
                    if model.get(key):
                        table(name,model[key])
                if audit:=model.get('audit'):
                    table('b2b-summary',[audit['exchange']])
                    for key,name in [('orders','consumer-orders'),('links','b2b'),('chains','production-chains'),
                                     ('opportunities','market-opportunities')]:
                        if audit[key]:
                            table(name,audit[key])
                if model.get('flows'):
                    table('city-balance',[model['flows']])
        if s.prefix+'strategy.jsonl' in s.files:
            config['model']=applied
            data('strategy-summary.json',s.read('strategy-summary.json') or s.progress.get('modelQueue'))
            table('strategy',s.rows('strategy.jsonl'),['tick','actorId','role','model','profile','timing','status','details'])
        data('settings.json', config)
        progress('Дневник решений')
        diary_report(s,z,table,diag,config)
        s.pickup.report(s,table)
        data('analysis.json', {k:v for k,v in analysis.items() if k not in ('shops','transport')})
        # Строка на фактическую выборку графика. Ни команды, ни события из recentEvents не входят.
        last_sample = initial = None
        objects = []
        windows={}
        def samples():
            nonlocal last_sample, initial
            for record in s.rows('economy-samples.jsonl'):
                last_sample = record.get('tick')
                if type(last_sample) is int:
                    objects.append(dict(objectsTick=last_sample,**{k:record.get(k) for k in (
                        'productionBuildings','activeProductions','existingBuildings','vehicles','population')}))
                if type(last_sample) is int:
                    # Последняя полная выборка за каждые 300 тиков, также в архиве паузы.
                    traders=(record.get('trading') or {}).get('enterprise') or []
                    if traders:
                        windows[max(0,last_sample-1)//300]=dict(tick=last_sample,
                            shops=sum(x['open']>0 for x in traders),stocked=sum(x['stocked']>0 for x in traders),
                            positions=sum(x['open'] for x in traders),regular=sum(x['regular'] for x in traders),
                            pending=sum(x['stats']['pendingUnits'] for x in traders),
                            oldest=max(x['stats']['oldest'] for x in traders),
                            longest=max(x['since'] for x in traders),
                            reviews=sum(x['stats']['reviews'] for x in traders),
                            recovered=sum(x['stats']['recovered'] for x in traders))
                if last_sample==0:
                    initial = record.get('treasuryBalanceMinor')
                yield {k:v for k,v in record.items() if k != 'recentEvents'}
        table('economy', (dict(tick=r.get('tick'), values={k:v for k,v in r.items() if k != 'tick'}) for r in samples()),
              ['tick','values'])
        table('agents', analysis.get('participants') or [])
        if commerce:=analysis.get('commerce'):
            table('negotiations-summary',[commerce['summary']])
            table('negotiations-links',commerce['links'],['seller','buyer','item','source','destination',
                'contracts','fulfilled','repeats','units','minor','sellerNetMinor'])
            table('negotiations',commerce['talks'],['id','start','end','buyer','seller','item','shelf','status',
                'reason','contract','deadline','units','price','delivered','paidMinor','taxMinor','fineMinor','refundMinor',
                'resultMinor','response','repeat','versions','events'])
        if analysis.get('trading'):
            table('market-snapshot', [analysis['trading']])
            if ops:=analysis['trading'].get('enterprise'):
                table('enterprise-history',windows.values())
                table('enterprise',[dict(tick=analysis['trading']['tick'],**{k:v for k,v in x.items()
                      if k not in ('stats','supply')},**x['stats']) for x in ops])
                table('provision',[dict(actor=x['actor'],**supply) for x in ops for supply in x['supply']],
                      ['actor','tick','line','item','stock','kits','cycle','runsOut','lead','incoming','elsewhere','room','outputIn','target'])
            if haul:=analysis['trading'].get('ownerHaul'):
                table('owner-haul', [dict(tick=analysis['trading']['tick'],**haul)])
            if adaptive:=analysis['trading'].get('adaptive'):
                table('adaptive-commerce',[{k:v for k,v in x.items() if k!='stats'} | x['stats'] for x in adaptive])
        if sectors := analysis.get('sectors'):
            if overview := sectors.get('marketSummary'):
                table('market-summary', [overview])
            if receipts := sectors.get('receipts'):
                table('market-pairs', receipts['links'], ['seller','buyer','item','source','destination','purchases','units','minor','collected','fulfilled',
                      'waitUnitTicks','longestWait','remaining','oldest'])
            table('industries', sectors['rows'])
            table('industry-owners', sectors['owners'])
            table('industry-links', sectors['links'], ['seller','buyer','paidMinor'])
            if market := sectors.get('market'):
                if traders := market.get('traders'):
                    if any(t.get('operations') for t in traders):
                        for name,key in [('enterprise-events','examples'),('enterprise-stalls','stalls'),('assortment','evidence')]:
                            rows=[dict(actor=t['actor'],**x) for t in traders if t.get('operations')
                                  for x in t['operations'][key]]
                            table(name,rows,None if rows else ['actor','item'])
                    table('market-trials', [dict(actor=t['actor'], style=t['style'], **t['stats']) for t in traders])
                    table('market-history', [dict(actor=t['actor'], **h) for t in traders for h in t['history']])
                table('market-decisions', market.get('counts') or [], ['actor','goal','item','stage','count'])
        def stocks():
            if s.prefix+'agents.csv' not in s.files or type(s.tick) is not int:
                return
            previous={}
            try:
                with s.open_frozen(s.prefix+'agents.csv') as src:
                    records=csv.DictReader(line.decode('utf-8-sig') for line in src)
                    if not {'tick','actor_id','stock_base_value_minor','stock_units'}<=set(records.fieldnames or ()):
                        return
                    for row in records:
                        tick=int(row['tick'])
                        if tick>s.tick or tick%100 and tick!=s.tick:
                            continue
                        actor,stock=int(row['actor_id']),int(row['stock_base_value_minor'])
                        prior=previous.get(actor)
                        yield dict(tick=tick,actor=actor,units=int(row['stock_units']),stockBaseMinor=stock,
                                   previousTick=prior[0] if prior else None,
                                   changeBaseMinor=stock-prior[1] if prior else None)
                        previous[actor]=(tick,stock)
            except (TypeError,KeyError,ValueError,OSError,csv.Error) as ex:
                s.record(s.prefix+'agents.csv','Нет полного ряда запасов',ex)
        table('stock',stocks(),['tick','actor','units','stockBaseMinor','previousTick','changeBaseMinor'])
        table('equipment', (r for r in diag.get('units', []) if r.get('kind') == 'equipment'))
        table('enterprises', (r for r in diag.get('units', []) if r.get('kind') != 'equipment'))
        samples17 = diag.get('community') or []
        if not samples17:
            samples17 = [dict(tick=r['tick'],city=r['community'],assets=[],market=[])
                         for r in s.rows('economy-samples.jsonl') if r.get('community')]
        table('population', (dict(tick=r['tick'],**{k:v for k,v in r['city'].items() if k!='data'},
                                  **r['city']['data']) for r in samples17))
        table('payments', diag.get('payments') or [])
        table('treasury',treasury(diag.get('payments'), samples17, initial))
        table('availability',diag.get('availability') or [])
        table('route-cycles',cycles)
        table('maintenance', (dict(tick=r['tick'], **{k:v for k,v in a.items() if k!='asset'}, **a['asset'])
                              for r in samples17 for a in r['assets']))
        table('constraints', (dict(tick=r['tick'], **m) for r in samples17 for m in r['market']))
        table('consumables', (dict(start=w,actor=a,kind=k,item=i,asset=e,**g) for (w,a,k,i,e),g in groups.items()
                              if k in ('MaintenanceUsed','BoxesUsed','MaintenanceDue')))
        table('transport', diag.get('transport') or [])
        auto = analysis.get('automation') or {}
        table('automation',auto.get('actors') or [])
        table('fleet-automation',auto.get('trucks') or [])
        study=s.read('model-study.json')
        if study:
            data('model-totals.json', {k:study.get(k) for k in ('total','actors','currentAttempt')})
        table('shops', diag.get('shops') or [])
        table('labor', (dict(mode=k, **v) for k,v in (diag.get('phases') or {}).items() if isinstance(v,dict)))
        windows = export_windows(diag)
        def by_actor():
            for window in windows:
                actors = window.get('actors')
                if isinstance(actors,dict):
                    for actor,values in actors.items():
                        if isinstance(values,dict):
                            flat=dict(start=window.get('startTick'),end=window.get('endTick'),actor=actor,**values)
                            if 'lineTicks' in values and 'advancedTicks' in values:
                                from research_industry import activity
                                flat.update(activity(values))
                            if 'ownerTravelTicks' in values and 'ownerLoadedTicks' in values:
                                flat.update(ownerEmptyTicks=values['ownerTravelTicks']-values['ownerLoadedTicks'],
                                            ownerOtherTicks=values.get('ownerSaleTicks'))
                            if 'incomeMinor' in values and 'spendingMinor' in values:
                                flat.update(cashFlowMinor=values['incomeMinor']-values['spendingMinor'])
                            yield flat
        table('production', by_actor())
        table('business', businesses(windows, milestones))
        table('operating', operating_rows(windows, diag.get('payments'), economic_events, config))
        if tables['operating']:
            z.writestr('operating.md', 'Оценка переработки в сотых монеты за окно. Выручка за продукцию плюс выпуск минус '
                'проданная продукция по базовым ценам, минус сырьё и расходники по базовым ценам, все зарплаты, энергия, '
                'перевозки без зарплат и налог. Закупки и вложения отдельно. Оценка не учитывает переоценку сырья, '
                'собственное время, амортизацию и незавершёнку. Это не чистая прибыль. Пустое поле при неполном журнале.')
        table('routes', diag.get('routes') or [])
        from research_migration import export_migration
        export_migration(table,(diag.get('industrial') or {}).get('windows') or [])
        table('economy-windows', ({k:v for k,v in w.items() if k not in ('actors','migration','cityChecks')} for w in windows))
        channels = defaultdict(list)
        for (start,a,k,i,e),g in groups.items():
            name = ('investments' if k.endswith(('Upgraded','Constructed','Outfitted')) or k.endswith('Purchased') and
                    k != 'ImportPurchased' else 'supply' if k.startswith(('Supply','Route','Logistics','Demand')) or
                    k == 'ShelfReplenished' else 'trade')
            channels[name].append(dict(start=start,actor=a,type=k,item=i,entity=e,**g))
        for name in ('trade','supply','investments'):
            table(name,channels[name])
        table('prices', (dict(start=start,item=i,channel=k,mean=p['minor']/p['units'],**p)
                         for (start,i,k),p in paid.items()))
        perf = ('tick','elapsedSeconds','simulationSeconds','serviceSeconds','pauseSeconds','ticksPerSecond',
                'ticksPerSecond30','ticksPerSecond60','phase','target','activeSeconds','checkpointSeconds','exportSeconds',
                'estimatedRemainingSeconds','etaTrend','etaBlocks','etaCheckpointSeconds','cpuAverage','cpuPeak','workingSetBytes','peakWorkingSetBytes')
        table('performance', (r for r in s.rows('performance.jsonl')), perf)
        def measured():
            i=0
            for row in performance_windows(s.rows('performance.jsonl')):
                while i<len(objects) and objects[i]['objectsTick']<=row['end']:
                    i+=1
                yield row if i==0 else dict(row,**objects[i-1])
        table('performance-windows',measured())
        table('checkpoints',s.rows('recovery-times.jsonl'))
        table('performance-phases',(dict(phase=k,**v) for k,v in (s.progress.get('phases') or {}).items()),
              ['phase','calls','milliseconds','allocatedBytes'])
        coverage=boundaries(s,diag,last_sample)
        coverage['industryState']='ready' if analysis.get('industrial') else 'inconsistent' if diag.get('industrial') else 'missing'
        data('performance-diagnostics.json',dict(researchMode=s.info['researchMode'], perTickHashes=s.info['perTickHashes'], coverage=coverage, version=2,
             journalMode=config.get('decisionJournal'),movementModel=config.get('movementModel'),
             journalBytes=(s.files.get(s.prefix+'decision-journal.jsonl') or (None,None))[1],
             recording=s.job.get('recording'), history=s.read('decisions-storage.json') if s.prefix+'decisions-storage.json' in s.files else None,
             totals={k:s.progress.get(k) for k in ('phases','scale','gc','allocatedBytes','checkpointSeconds',
                'checkpointBytes','checkpointTick','checkpointMs','dataBytes','workerLimit','pipelineHashes','indexedHistory','workingSetBytes','peakWorkingSetBytes',
                'simulationSeconds','serviceSeconds','modelWaitSeconds','exportSeconds','pauseSeconds')},
             note='Фазы вложены и могут выполняться параллельно. Скорость по времени симуляции. '
                  'Размеры и счётчики истории на конец интервала. Пустое поле означает отсутствие измерения.'))
        data('diagnostics.json', dict(researchMode=s.info['researchMode'],perTickHashes=s.info['perTickHashes'],coverage=coverage, issues=list(s.issues.values()), missing=s.missing, excluded=s.notes,
             summary={k:s.progress.get(k) for k in perf}, limits=(analysis.get('health') or {}).get('limits')))
        data('manifest.json', dict(s.info, format='delsk-economic-2', metricsVersion=diag.get('metricsVersion',1) if diag else None, simulation=config['simulation'],
             tables=tables, reportState=s.report_state, industryState=coverage['industryState'], incomplete=not s.info['attemptComplete'] or bool(s.issues or s.missing),
             units='minor = 0.01 монеты. transport, trade, prices, supply и investments группируются по 100 тиков. '
                   'У производства границы start < tick <= end. Нет строк = данные не наблюдались.',
             availability='Вложенные структуры в ячейках CSV записаны в JSON. В routes только активные планы. '
                          'В supply для RouteCompleted указаны выгруженные штуки и оплата цикла с последним тиком. '
                          'Не прибавлять к RouteWages. В route-cycles отдельно видны незакрытые и прерванные циклы. '
                          'Доступность сырья проверяется на границе среза. Каналы могут пересекаться. '
                          'В business даты сделок относятся к владельцу. Вождение входит в движение.',
             sources='Экономические выборки, диагностика, агрегаты платежей и движения. Каналы не суммировать.',
             preparationSeconds=round(time.monotonic()-started, 4)))
    s.incomplete = not s.info['attemptComplete'] or bool(s.issues or s.missing)
    return stream.tell()


class Excluded(ValueError):
    """Только фиксированные сообщения без содержимого файла."""


class Filtered(Excluded):
    pass


class PackageError(RuntimeError):
    pass


def verify_index(stream,storage,closed):
    from research_decision_archive import verify_archive, NAME, LIMIT as PAGE_LIMIT
    verify_archive(stream,storage)
    if closed.get('controllerHistory') != NAME or closed.get('controllerDecisionTurns') != storage['turns']:
        raise Excluded('граница решений не совпала с описанием архива')
    with zipfile.ZipFile(stream) as archive:
        entries = archive.infolist()
        if sum(item.file_size for item in entries) > MAX_BYTES or any(item.file_size > PAGE_LIMIT for item in entries):
            raise Excluded('превышен лимит распакованного журнала')
        index = json.loads(archive.read('index.json'))
        if (index['version'] != 1 or len(index['rows']) != storage['turns']
                or not 0 <= index['nodes'] <= 8_000_000 or len(index['rows']) > 2_000_000
                or index['nodePage'] != 2048 or index['turnPage'] != 128):
            raise Excluded('неизвестный индекс решений')
        wanted = {'index.json'}
        for name,n,k in [('turns',storage['turns'],128),('nodes',index['nodes'],2048)]:
            wanted.update(f'{name}/{i}' for i in range((n+k-1)//k))
        if len(entries) != len(wanted) or set(archive.namelist()) != wanted:
            raise Excluded('неполный или неоднозначный архив решений')
        for item in entries:
            with archive.open(item) as page:
                check_stream(page)
            if item.filename.startswith('turns/'):
                for turn in json.loads(archive.read(item)):
                    check_stream(io.BytesIO(turn['metadata'].encode()))


def verify_payload(value):
    encoded_payload = value['payloadJson']
    if not isinstance(encoded_payload, str) or value.get('formatVersion') not in (1, 2, 3):
        raise Excluded('неизвестный формат конверта checkpoint')
    raw = encoded_payload.encode('utf-8')
    if hashlib.sha256(raw).hexdigest() != value.get('sha256'):
        raise Excluded('не совпала контрольная сумма payloadJson')
    if value['formatVersion'] == 1:
        check_stream(io.BytesIO(raw))
        return
    try:
        payload = base64.b64decode(raw, validate=True)
    except ValueError:
        raise Excluded('некорректный base64 в payloadJson') from None
    with gzip.GzipFile(fileobj=io.BytesIO(payload)) as data:
        check_stream(data)


def check_stream(stream):
    # Непрозрачные архивы оставляем побайтно только после проверки содержимого.
    total = 0
    digest = hashlib.sha256()
    tail = b''
    while block := stream.read(1024**2):
        total += len(block)
        digest.update(block)
        if total > 16 * MAX_BYTES:
            raise Excluded('превышен предел распакованных данных')
        data = tail + block
        lower = data.lower()
        # On multi-GiB decision logs skip the word-boundary scan when the
        # required literal is absent. Both checks include the previous tail.
        key_match = b'sk-' in lower and re.search(rb"\bsk-[a-z0-9_-]{12,}", lower)
        if key_match or any(tag in lower for tag in (b'authorization', b'bearer ', b'api_key', b'apikey', b'api-key',
                 b'password', b'secret', b'"token"', b'access_token', b'accesstoken', b'auth-token', b'headers', b'lab-token', b'refresh_token', b'auth_token', b'token=', b'token:')):
            raise Filtered('фильтр секретов обнаружил потенциально чувствительные данные')
        tail = data[-128:]
    return total, digest.hexdigest()


def main():
    parser = argparse.ArgumentParser(description='Создать ZIP из копии сохранённой серии Delsk')
    parser.add_argument('series', type=Path, help='Каталог с series.json')
    parser.add_argument('--job')
    parser.add_argument('--attempt', type=int)
    args = parser.parse_args()
    meta = json.loads((args.series/'series.json').read_text(encoding='utf-8-sig'))
    jobs = meta.pop('jobs')
    meta['seriesProgress'] = series_progress(jobs)
    jobs = [j for j in jobs if j.get('attempt') and (not args.job or args.job == j['id'])]
    if len(jobs) != 1:
        parser.error('Выберите один начатый прогон через --job')
    job = jobs[0]
    snap = Snapshot(args.series, meta | dict(job=job), job['attempt'] if args.attempt is None else args.attempt)
    path = Path('analysis-'+snap.info['snapshotId']+'.zip').resolve()
    if path.is_relative_to(args.series.resolve()):
        parser.error('Запустите команду вне каталога результатов')
    with path.open('xb') as stream:
        snap.package(stream)
    if snap.incomplete:
        path = path.rename(path.with_name(path.stem+'-partial.zip'))
        print('Неполный пакет. Проверьте reportState, issues и excluded в manifest.json.')
    print(path)


if __name__ == '__main__':
    main()
