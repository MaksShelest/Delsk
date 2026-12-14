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
from pathlib import Path
import zlib

from research_evidence import MAX_BYTES, MAX_FILES, digest_copy, valid_name
from research_lab import unique

SECRET = re.compile(r'authorization|bearer\s+|api[-_ ]?key|(?:access|refresh|auth|secret|lab)[-_ ]?token|'
                    r'\btoken\b\s*["\']?\s*[:=]|password|secret|\bsk-[a-zA-Z0-9_-]{12,}|://[^/\s]+@', re.I)
LIVE = {'resources.json', 'executor-requests.jsonl', 'resolved-settings.json', 'resolved-model.json', 'world-scenario.json', 'world-frames.jsonl', 'world-index.jsonl',
        'economy-samples.jsonl', 'live-events.jsonl', 'live-decisions.jsonl', 'model-transcripts.jsonl',
        'performance.jsonl', 'candidate-trace.jsonl'}
REQUIRED = ('resolved-settings.json', 'manifest.json', 'summary.json', 'economy-samples.jsonl',
            'performance.jsonl', 'agents.csv', 'metrics.csv', 'commands.jsonl', 'events.jsonl')
REDACTED = '[скрыто]'
LIMIT = 128 * 1024**2


def clean(value):
    if isinstance(value, dict):
        # У свежих счётчиков fullEconomy номера участников целые. После
        # чтения queue.json они уже строки. Не теряем значения при коллизии.
        result = {}
        for key, item in value.items():
            if type(key) is int:
                key = str(key)
            if SECRET.search(key) or key.lower().endswith(('token', 'headers', 'cookie')) or key.lower() == 'key':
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


def capture(lab, key, job, attempt):
    with lab.lock:
        try:
            lab.views.attempt(key, job, attempt)
            folder = lab.views.folder(key)
        except (ValueError, TypeError) as error:
            raise InvalidSelection from error
        series = lab.views.series(key)
        item = next(j for j in series['jobs'] if j['id'] == job)
        meta = copy.deepcopy({k: series.get(k) for k in ('id', 'commit', 'commitVerified', 'binaries', 'plan', 'inputs')})
        meta['job'] = copy.deepcopy(item)
    return Snapshot(folder, meta, int(attempt))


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
        self.info = dict(version=1, snapshotId=uuid.uuid4().hex, observedUtc=datetime.now(timezone.utc).isoformat(),
                         series=meta['id'], job=job['id'], attempt=attempt, status=self.status, startTick=self.start,
                         tick=self.tick, target=job.get('ticks'), seed=job.get('seed'), commit=meta.get('commit'), commitVerified=meta.get('commitVerified'),
                         heartbeat=self.progress.get('heartbeatAt'), rules=self.progress.get('rulesVersion'),
                         configHash=self.progress.get('configHash'), heartbeatVersion=self.progress.get('version'))
        self.freeze()
        if self.summary and self.tick is not None and self.summary.get('tick') != self.tick:
            self.record(self.prefix+'summary.json', 'тик сводки не совпадает с границей снимка', ValueError())
        expected = ['hiring-summary.json','hiring-journal.jsonl'] if 'hiring' in job else list(REQUIRED)
        if not self.live:
            closed = self.read('export-complete.json')
            if (closed.get('controllerHistory') == 'decisions.jsonl.gz' or self.prefix+'decisions-storage.json' in self.files
                    or self.prefix+'decisions.jsonl.gz' in self.files):
                expected += ['decisions-storage.json', 'decisions.jsonl.gz', 'export-complete.json']
                if closed and (closed.get('complete') is not True or closed.get('tick') != self.tick):
                    self.record(self.prefix+'export-complete.json', 'не подтверждена граница архива', ValueError())
        self.missing = [name for name in expected if self.prefix+name not in self.files]
        for name in self.missing:
            self.notes.setdefault(self.prefix + name, 'файл отсутствует или ещё записывается')
        optional = {'resources.json'}
        if current and not self.live:
            optional.update(n for n in job.get('artifacts', []) if isinstance(n, str) and
                            re.fullmatch(r'[\w.-]+\.(?:jsonl?|csv)', n) and not SECRET.search(n))
        if job.get('mode') == 'hybrid':
            for name in ('model-study.json', 'model-decisions.jsonl', 'model-transcripts.jsonl'):
                optional.add(name)
                if self.prefix + name not in self.files:
                    self.notes[self.prefix + name] = 'нет отдельной записи для этого режима или состояния'
        self.optional_missing = sorted(n for n in optional if n not in expected and self.prefix+n not in self.files
                                       and n not in ('run-progress.json', 'progress.json'))
        if not self.progress and 'hiring' not in job:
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
        elif (self.missing or any(i['stage'] in ('read','format') for i in self.issues.values())
              or 'tick' in self.notes):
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
                elif path.suffix not in ('.json', '.jsonl', '.log', '.csv') and path.name != 'decisions.jsonl.gz':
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

    def read(self, name, boundary=True, *, base=None, limit=LIMIT):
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
                    if tick is not None and type(tick) is not int:
                        raise ValueError()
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
        text = self.markdown()
        report_ms = (time.monotonic()-started)*1000
        with zipfile.ZipFile(stream, 'w', zipfile.ZIP_DEFLATED, compresslevel=3) as archive:
            def add(name, source, **stats):
                size = source.seek(0, 2)
                if size > self.remaining:
                    self.notes[name] = 'превышен лимит пакета 2 ГиБ'
                    return
                source.seek(0)
                try:
                    with archive.open(name, 'w', force_zip64=True) as dst:
                        self.index[name] = stats | digest_copy(source, dst, self.remaining)
                except (OSError, ValueError) as error:
                    # Отказ записи ZIP нельзя принять за пропуск исходного файла.
                    raise PackageError(name) from error
                self.remaining -= size
            self.remaining = MAX_BYTES
            if text is not None:
                add('report.md', io.BytesIO(text.encode()))
            add('selection.json', io.BytesIO(encoded(self.meta)))
            if self.progress:
                add(self.prefix+'run-progress.json', io.BytesIO(encoded(self.progress)))
            for name in sorted(self.files, key=lambda n: (n.endswith('.gz'), self.files[n][1])):
                path, size, inode = self.files[name]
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
                                    verify_payload(value)
                            safe = clean(value)
                            if safe != value:
                                stats['redacted'] = True
                                raw = encoded(safe)
                            temp.write(raw)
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
                except (ValueError, IndexError, csv.Error, RecursionError) as error:
                    self.record(name, 'ошибка формата или превышен лимит чтения', error)
            self.incomplete = bool(self.notes) or self.availability()['dataState'] != 'saved'
            archive.writestr('manifest.json', encoded(self.info | self.availability() | dict(
                files=self.index, excluded=self.notes, incomplete=self.incomplete,
                reportMs=report_ms, packagingThroughDataMs=(time.monotonic()-started)*1000,
                scope='One attempt. JSONL through tick, complete lines only. Telemetry at heartbeat. Original file hashes apply before redaction.')))
        return stream.tell()


class Excluded(ValueError):
    """Только фиксированные сообщения без содержимого файла."""


class Filtered(Excluded):
    pass


class PackageError(RuntimeError):
    pass


def verify_payload(value):
    encoded_payload = value['payloadJson']
    if not isinstance(encoded_payload, str) or value.get('formatVersion') not in (1, 2):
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
        if re.search(rb"\bsk-[a-z0-9_-]{12,}", lower) or any(tag in lower for tag in (b'authorization', b'bearer ', b'api_key', b'apikey', b'api-key',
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
    jobs = [j for j in meta.pop('jobs') if j.get('attempt') and (not args.job or args.job == j['id'])]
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
        print('Неполный пакет. Проверьте reportState, issues и excluded в manifest.json.')
    print(path)


if __name__ == '__main__':
    main()
