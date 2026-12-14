"""Снимок одной попытки. Читает только сохранённые результаты, без Runner и модели."""
import argparse
import base64
import copy
import csv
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
        self.meta = clean(meta)
        self.job = job = self.meta['job']
        self.attempt = attempt
        self.prefix = f"runs/{job['id']}/{attempt}/"
        self.root = self.folder / self.prefix
        if not valid_name(self.prefix.rstrip('/')) or self.root.resolve() != self.root:
            raise ValueError('Недопустимый каталог попытки')
        current = attempt == job['attempt']
        if not current:
            for field in ('metrics', 'result', 'error', 'command', 'check', 'logs', 'artifacts',
                          'modelStudyResult', 'resumeAttempt', 'progress', 'budgetSource'):
                job.pop(field, None)
        for field in ('attemptOrigins', 'attemptStartTicks', 'diagnostics'):
            if field in job:
                job[field] = {k:v for k,v in job[field].items() if k == str(attempt)}
        self.live = current and job['status'] in ('running', 'paused')
        self.notes = {}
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
        for name in REQUIRED:
            if self.prefix + name not in self.files:
                self.notes.setdefault(self.prefix + name, 'файл отсутствует или ещё записывается')
        if job.get('mode') == 'hybrid':
            for name in ('model-study.json', 'model-decisions.jsonl', 'model-transcripts.jsonl'):
                if self.prefix + name not in self.files:
                    self.notes[self.prefix + name] = 'нет отдельной записи для этого режима или состояния'
        if not self.progress:
            self.notes[self.prefix+'run-progress.json'] = 'нет heartbeat'
        if self.tick is None:
            self.notes['tick'] = 'не удалось установить завершённый тик'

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

    def read(self, name, boundary=True):
        if boundary and self.prefix + name not in self.files:
            return {}
        path = self.root/name
        try:
            if path.resolve() != path or not path.is_file() or path.stat().st_size > LIMIT:
                return {}
            value = clean(json.loads(path.read_bytes()))
            return value if isinstance(value, dict) else {}
        except (ValueError, OSError):
            self.notes[name] = 'JSON недоступен или не завершён'
            return {}

    def records(self, name, stats):
        path, size, inode = self.files[name]
        with path.open('rb') as stream:
            if path.resolve() != path or path.stat().st_ino != inode:
                raise Excluded('файл заменён после фиксации границы')
            while stream.tell() < size:
                raw = stream.readline(min(size - stream.tell(), LIMIT))
                if not raw or len(raw) >= LIMIT or not raw.endswith(b'\n'):
                    self.notes[name] = 'пропущен неполный или слишком большой хвост'
                    break
                try:
                    row = json.loads(raw)
                    tick = row.get('tick', row.get('submittedAtTick'))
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
                    yield row, raw
                except (TypeError, ValueError, AttributeError, KeyError):
                    self.notes[name] = 'пропущена некорректная запись'

    def rows(self, name):
        if self.prefix + name in self.files:
            for row, _ in self.records(self.prefix + name, {}):
                yield clean(row)

    def package(self, stream):
        from research_analysis_report import report
        started = time.monotonic()
        text = report(self)
        report_ms = (time.monotonic()-started)*1000
        with zipfile.ZipFile(stream, 'w', zipfile.ZIP_DEFLATED, compresslevel=3) as archive:
            def add(name, source, **stats):
                size = source.seek(0, 2)
                if size > self.remaining:
                    self.notes[name] = 'превышен лимит пакета 2 ГиБ'
                    return
                source.seek(0)
                with archive.open(name, 'w', force_zip64=True) as dst:
                    self.index[name] = stats | digest_copy(source, dst, self.remaining)
                self.remaining -= size
            self.remaining = MAX_BYTES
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
                            value = json.loads(raw)
                            if isinstance(value, dict):
                                stats['version'] = value.get('version', value.get('schemaVersion'))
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
                            with path.open('rb') as source:
                                digest_copy(source, temp, size)
                            temp.seek(0)
                            with gzip.GzipFile(fileobj=temp, mode='rb') as data:
                                check_stream(data)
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
                    self.notes[name] = str(error)
                except (gzip.BadGzipFile, EOFError, zlib.error):
                    self.notes[name] = 'не удалось распаковать gzip или проверить его CRC'
                except (UnicodeError, json.JSONDecodeError):
                    self.notes[name] = 'не удалось прочитать текст или JSON'
                except OSError:
                    self.notes[name] = 'файл недоступен для чтения'
                except (ValueError, IndexError, csv.Error):
                    self.notes[name] = 'ошибка формата или превышен лимит чтения'
            archive.writestr('manifest.json', encoded(self.info | dict(files=self.index, excluded=self.notes,
                reportMs=report_ms, packagingThroughDataMs=(time.monotonic()-started)*1000,
                scope='One attempt. JSONL through tick, complete lines only. Telemetry at heartbeat. Original file hashes apply before redaction.')))
        return stream.tell()


class Excluded(ValueError):
    """Только фиксированные сообщения без содержимого файла."""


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
    tail = b''
    while block := stream.read(1024**2):
        total += len(block)
        if total > 16 * MAX_BYTES:
            raise Excluded('превышен предел распакованных данных')
        data = tail + block
        lower = data.lower()
        if re.search(rb"\bsk-[a-z0-9_-]{12,}", lower) or any(tag in lower for tag in (b'authorization', b'bearer ', b'api_key', b'apikey', b'api-key',
                 b'password', b'secret', b'"token"', b'access_token', b'accesstoken', b'auth-token', b'headers', b'lab-token', b'refresh_token', b'auth_token', b'token=', b'token:')):
            raise Excluded('фильтр секретов обнаружил потенциально чувствительные данные')
        tail = data[-128:]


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
    print(path)


if __name__ == '__main__':
    main()
