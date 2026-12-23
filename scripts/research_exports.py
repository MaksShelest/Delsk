"""Одна очередь производных материалов на владельца лаборатории."""
from collections import deque
from contextlib import contextmanager
import errno
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import threading
import time
import uuid
import zipfile

from research_analysis import Snapshot, economic_package, selection, SECRET

VERSION = 'economy-675-1'
TTL = 24 * 3600
ACTIVE = ('queued', 'working')
FILES = {'zip': 'archive.zip', 'md': 'report.md', 'summary': 'summary.json'}
OWNED = (*FILES.values(), 'writing.tmp', 'ready.json', 'ready.tmp')
MARKER = 'delsk-export-v1'
ROOT = '.analysis-cache-v1'


def put(path, data):
    temporary = path.with_suffix('.tmp')
    try:
        stream = temporary.open('x', encoding='utf-8')
    except FileExistsError:
        raise ValueError('Конфликт временного файла')
    try:
        with stream:
            json.dump(data, stream, ensure_ascii=False, allow_nan=False)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, path)
    finally:
        temporary.unlink(missing_ok=True)


def stamp(path):
    if path.resolve() != path or not path.is_file():
        raise ValueError('Небезопасный путь или файл отсутствует')
    st = path.stat()
    return [st.st_size, st.st_mtime_ns, st.st_ctime_ns, st.st_ino]


def identity(args, kind):
    folder, meta, attempt = args
    job = meta['job']
    root = folder/'runs'/job['id']/str(attempt)
    if root.resolve() != root or not root.is_relative_to(folder):
        raise ValueError('Проверьте каталог попытки')
    # В соседнем мире могут меняться прогресс серии и технические ресурсы.
    # Они не меняют результаты выбранного мира и его паспорт на момент снимка.
    key = [VERSION, kind, meta['id'], job['id'], job.get('arm'), job.get('seed'), attempt,
           job.get('ticks'), job.get('status'), job.get('attempt'), meta['plan'], meta.get('inputs'),
           meta.get('commit'), meta.get('binaries'), job.get('attemptOrigins')]
    live = job.get('status') in ('running', 'paused') and job['attempt'] == attempt
    files = []
    for base in (root, folder/'inputs', folder/'checks'):
        if not base.is_dir() or base.resolve() != base:
            continue
        for path in sorted(base.rglob('*')):
            if base.name == 'checks' and not path.name.startswith(f"{job['id']}-a{attempt}."):
                continue
            if path.resolve() != path or not path.is_file() or path.name.endswith('.tmp'):
                continue
            if live and path.name in ('run-progress.json', 'progress.json'):
                p = json.loads(path.read_bytes())
                files.append([path.name, p.get('lastCompletedTick', p.get('tick')), p.get('configHash')])
            else:
                files.append([path.relative_to(folder).as_posix(), stamp(path)])
    for number in {attempt, job.get('attemptOrigins', {}).get(str(attempt))}:
        if type(number) is int:
            for path in sorted(root.parent.glob(str(number)+'-*.json*')):
                if path.is_file() and path.resolve() == path:
                    files.append([path.name, stamp(path)])
    raw = json.dumps([key, files], sort_keys=True, separators=(',', ':')).encode()
    return hashlib.sha256(raw).hexdigest()


def reason(error):
    while error.__cause__:
        error = error.__cause__
    if isinstance(error, OSError):
        if error.errno == errno.ENOSPC:
            return 'Недостаточно места на диске. Освободите место и повторите.'
        return 'Ошибка доступа к файлу. Проверьте путь и права.'
    if isinstance(error, MemoryError):
        return 'Недостаточно памяти для аналитики.'
    return 'Не удалось проверить материалы. Проверьте полноту исходных данных и повторите.'


def build(args, folder, kind, notify):
    """Тот же снимок и расчёт, что в синхронном API. Публикация только после проверки."""
    notify(stage='Сбор данных')
    snap = Snapshot(*args)
    if snap.availability()['dataState'] in ('noDirectory', 'missing'):
        raise FileNotFoundError()
    notify(tick=snap.tick, live=snap.live, complete=snap.info['attemptComplete'],
           sourceBytes=sum(size for _, size, _ in snap.files.values()))

    def publish(name, raw):
        path = folder / FILES[name]
        with path.open('xb') as f:
            f.write(raw)
        notify(material=name, stamp=stamp(path))

    def publish_report(text):
        notify(stage='Формирование файлов')
        publish('md', text.encode())
        if snap.analysis is not None:
            from research_analysis import clean
            fields = ('version', 'metricsVersion', 'tick', 'sampleTick', 'health', 'participants', 'cityEconomy')
            summary = dict(researchMode=snap.info.get("researchMode","scientific"), perTickHashes=snap.info.get("perTickHashes",True),
                           tick=snap.tick, seed=snap.info['seed'], stateHash=snap.summary.get('stateHash'),
                           status=snap.status, analysis=clean({k:snap.analysis[k] for k in fields if k in snap.analysis}))
            publish('summary', json.dumps(summary, ensure_ascii=False, allow_nan=False).encode())

    snap.publish_report = publish_report
    snap.export_progress = lambda stage: notify(stage=stage)
    snap.export_count = lambda rows, files=0: notify(rows=rows, files=files)
    temp = folder/'writing.tmp'
    with temp.open('xb') as stream:
        if kind == 'economy':
            size = economic_package(snap, stream, snap.export_progress)
        else:
            size = snap.package(stream)
        stream.flush()
        os.fsync(stream.fileno())
    notify(stage='Проверка архива')
    with zipfile.ZipFile(temp) as archive:
        manifest = json.loads(archive.read('manifest.json'))
        for key in ('series', 'job', 'attempt', 'tick', 'seed'):
            if manifest[key] != snap.info[key]:
                raise ValueError()
        names = set(archive.namelist())
        if kind == 'economy':
            if not {'analysis.json', 'settings.json', 'report.md', 'diagnostics.json'} <= names:
                raise ValueError()
            if any(count and name+'.csv' not in names for name, count in manifest['tables'].items()):
                raise ValueError()
        elif not set(manifest['files']) <= names:
            raise ValueError()
        notify(totalPlain=sum(item.file_size for item in archive.infolist()))
        for item in archive.infolist():
            with archive.open(item) as src:
                while data := src.read(1024 * 1024):
                    notify(verified=len(data))
    if temp.stat().st_size != size:
        raise ValueError()
    os.replace(temp, folder/FILES['zip'])
    notify(result=stamp(folder/FILES['zip']), incomplete=bool(manifest['incomplete']),
           report=snap.report_state, issues=len(snap.issues), missing=len(snap.missing))


def worker():
    # Изолируем память расчёта от очереди Runner. Закрытый канал означает уход владельца.
    def notify(**message):
        print(json.dumps(message), flush=True)
    try:
        if hasattr(os, 'nice'):
            os.nice(10)
        root, meta, attempt, folder, kind = json.load(sys.stdin.buffer)
        build((Path(root), meta, attempt), Path(folder), kind, notify)
    except Exception as error:
        notify(error=reason(error), exception=type(error).__name__)
        return 1
    return 0


def directory(path):
    return path.resolve() == path and path.is_dir() and not path.is_symlink()


def owned(path):
    marker = path/MARKER
    return (re.fullmatch('[a-f0-9]{32}', path.name) and directory(path) and marker.resolve() == marker
            and marker.is_file() and marker.stat().st_size == 32 and marker.read_text() == path.name)


def discard(path):
    # Даже в собственном каталоге не обходим дерево и не удаляем посторонние файлы.
    if not owned(path):
        return
    for name in OWNED:
        item = path/name
        if item.resolve() == item and item.is_file() and not item.is_symlink():
            item.unlink()
    if set(path.iterdir()) == {path/MARKER}:
        (path/MARKER).unlink()
        path.rmdir()


def target(data):
    ids = {k: data[k] for k in ('id', 'job')}
    if any(not isinstance(s, str) or not re.fullmatch(r'[\w.-]{1,128}', s) or SECRET.search(s)
           or s in ('.', '..') for s in ids.values()):
        raise ValueError('Проверьте серию и задание')
    return dict(**ids, attempt=int(data['attempt']))


def transition(task, stage):
    now = time.time()
    old = task.get('stage')
    if stage != old:
        if old:
            times = task['seconds']
            times[old] = round(times.get(old, 0) + now - task['since'], 4)
        task.update(stage=stage, since=now, progress=now)


class Exports:
    def __init__(self, lab):
        self.lab = lab
        self.root = lab.workspace/ROOT
        self.prefs = lab.workspace/'research-options.local.json'
        self.options = dict(automatic=True, pins=[])
        self.tasks = {}
        self.latest = None
        self.pending = None
        self.analysis_slot = threading.Lock()
        self.child = None
        self.running = None
        self.closing = False
        self.lock = threading.Condition()
        self.events = deque(maxlen=64)
        self.warning = ''
        self.restore()
        self.thread = threading.Thread(target=self.run, name='ResearchExports', daemon=True)
        self.thread.start()

    def restore(self):
        try:
            if self.prefs.is_file() and self.prefs.resolve() == self.prefs:
                self.options = self.valid(json.loads(self.prefs.read_bytes()))
        except (OSError, ValueError, TypeError, RuntimeError):
            self.warning = 'Не удалось прочитать локальные настройки.'
        try:
            if not directory(self.root):
                return
            for path in self.root.iterdir():
                try:
                    if not owned(path):
                        continue
                    ready = path/'ready.json'
                    if ready.is_file() and ready.resolve() == ready and ready.stat().st_size < 32768:
                        t = json.loads(ready.read_bytes())
                        if self.valid_entry(t, path):
                            self.tasks[t['uid']] = t
                            leftover = path/'ready.tmp'
                            if leftover.resolve() == leftover and leftover.is_file():
                                leftover.unlink()
                            continue
                    discard(path)
                except (KeyError, OSError, TypeError, ValueError, RuntimeError):
                    self.warning = 'Часть временных файлов требует повторной подготовки.'
                    try:
                        discard(path)
                    except (OSError, RuntimeError):
                        pass
            self.cleanup()
        except (OSError, ValueError, TypeError, RuntimeError):
            self.warning = 'Не удалось прочитать локальные настройки или кэш.'

    @staticmethod
    def valid_entry(t, path):
        # Оборванная запись или сбой диска не должны сломать запуск очереди.
        return (isinstance(t, dict) and t['version'] == VERSION and t['uid'] == path.name
                and t['state'] == 'ready' and t['kind'] in ('economy','full')
                and t['users'] == 0 and type(t['auto']) is bool and t['selection'] == target(t['selection'])
                and re.fullmatch('[a-f0-9]{64}', t['key']) and isinstance(t['seconds'], dict)
                and isinstance(t['stage'], str) and t['last'] + TTL > time.time()
                and all(isinstance(t[k], (int,float)) for k in ('started','ended','progress','hits','requests'))
                and isinstance(t['materials'], dict) and 'zip' in t['materials']
                and all(k in FILES and stamp(path/FILES[k]) == v for k,v in t['materials'].items()))

    @staticmethod
    def valid(data):
        if not isinstance(data, dict):
            raise ValueError('Неверные настройки лаборатории')
        pins, automatic = data.get('pins'), data.get('automatic')
        if (type(automatic) is not bool or not isinstance(pins, list) or len(pins) > 3 or
            any(not isinstance(p, dict) or set(p) != {'key', 'label'} or
                any(not isinstance(v, str) or not 1 <= len(v) <= 256 for v in p.values()) for p in pins)
                or len({p['key'] for p in pins}) != len(pins)):
            raise ValueError('Неверные настройки лаборатории')
        return dict(pins=pins, automatic=automatic)

    def preferences(self, data):
        with self.lock:
            options = self.valid(self.options | data)
            put(self.prefs, options)
            self.options = options
            if not options['automatic']:
                self.pending = None
                for t in self.tasks.values():
                    if t['auto'] and t['state'] in ACTIVE:
                        self.cancel(t, 'Автоподготовка отключена')
            return options

    def finished(self, series, job):
        if job['status'] != 'succeeded' or 'hiring' in job or job.get('profile'):
            return
        with self.lock:
            if not self.closing and self.options['automatic']:
                self.pending = self.latest = dict(id=series, job=job['id'], attempt=job['attempt'])
                for t in self.tasks.values():
                    if t['auto'] and t['requests'] == 1 and t['selection'] != self.latest and t['state']=='queued':
                        self.cancel(t, 'Завершён следующий мир')
                self.lock.notify()

    def selected(self, ids):
        return selection(self.lab, ids['id'], ids['job'], ids['attempt'])

    def remember(self, t):
        path = self.root/t['uid']
        if not owned(path):
            raise ValueError('Нет временного каталога')
        put(path/'ready.json', {**t, 'users': 0})

    def touch(self, t):
        t['last'] = time.time()
        try:
            self.remember(t)
        except (OSError, ValueError):
            # Даже на заполненном диске можно забрать ранее проверенный результат.
            self.warning = 'Время обращения не удалось сохранить. Проверьте место на диске.'

    def request(self, data, auto=False):
        ids = target(data)
        kind = data.get('kind', 'economy')
        if kind not in ('economy', 'full'):
            raise ValueError('Неизвестный материал')
        args = self.selected(ids)
        key = identity(args, kind)
        with self.lock:
            if self.closing or auto and (ids != self.latest or not self.options['automatic']):
                return
            self.cleanup()
            for t in reversed(self.tasks.values()):
                if t['key'] != key or t.get('discard'):
                    continue
                if t['state'] in ACTIVE or t['state'] == 'ready' and not data.get('force'):
                    if auto and kind == 'economy' and not t.get('incomplete'):
                        t['auto'] = True
                    if t['state'] == 'ready':
                        if not all(self.intact(t, k) for k in t['materials']):
                            t.update(discard=True)
                            continue
                        t['hits'] += 1
                        self.touch(t)
                    t['requests'] += 1
                    self.lock.notify()
                    return self.view(t)
            if sum(t['state'] in ACTIVE for t in self.tasks.values()) >= 8:
                raise ValueError('Очередь аналитики заполнена. Повторите позже.')
            now = time.time()
            task = dict(version=VERSION, uid=uuid.uuid4().hex, key=key, selection=ids, kind=kind,
                        state='queued', started=now, last=now, requests=1, hits=0, auto=auto,
                        seconds={}, materials={}, users=0, rows=0, files=0, verified=0)
            transition(task, 'Ожидание исполнителя')
            self.tasks[task['uid']] = task
            self.lock.notify()
            return self.view(task)

    @staticmethod
    def view(t):
        now = time.time()
        return {**t, 'materials': {k: v[0] for k, v in t['materials'].items()}, 'seconds': dict(t['seconds']),
                'elapsed': round(t.get('ended', now)-t['started'], 2),
                'idle': round(now-t['progress'], 1) if t['state'] in ACTIVE else 0}

    def status(self, data):
        ids = target(data)
        with self.lab.lock:
            self.lab.views.attempt(ids['id'], ids['job'], ids['attempt'])
        with self.lock:
            jobs = [self.view(t) for t in self.tasks.values() if t['selection'] == ids and not t.get('discard')]
            return dict(jobs=sorted(jobs, key=lambda t: t['started'], reverse=True), warning=self.warning)

    def intact(self, t, material):
        path = self.root/t['uid']
        try:
            return owned(path) and stamp(path/FILES[material]) == t['materials'].get(material)
        except (OSError, ValueError, RuntimeError):
            return False

    def cancel(self, t, message):
        if t['state'] not in ACTIVE:
            return
        transition(t, 'Отменено')
        t.update(state='cancelled', ended=time.time(), reason=message)
        if self.running == t['uid'] and self.child and self.child.poll() is None:
            self.child.terminate()

    def stop(self, data):
        with self.lock:
            t = self.tasks[data['uid']]
            if t['selection'] != target(data):
                raise ValueError('Выбрана другая попытка')
            self.cancel(t, 'Отменено пользователем')
            return self.view(t)

    def cleanup(self, clear=False):
        now = time.time()
        if clear:
            self.pending = None
        history = sorted(self.tasks.values(), key=lambda t: t['started'], reverse=True)
        kept = set()
        for t in history:
            uid = t['uid']
            if clear:
                self.cancel(t, 'Ручная очистка')
            if t['state'] in ACTIVE:
                continue
            expired = now-t['last'] >= TTL
            if t['state'] == 'ready':
                # Один автоматический результат, ещё две экономические и одна полная выдача.
                slot = 'auto' if t['auto'] else t['kind']
                if slot == 'economy' and slot in kept:
                    slot = 'older'
                if slot in kept:
                    expired = True
                if not expired and not clear and not t.get('discard'):
                    kept.add(slot)
                    continue
            if clear or expired:
                t['discard'] = True
            if t['users'] or uid == self.running:
                continue
            try:
                discard(self.root/uid)
            except (OSError, RuntimeError):
                self.warning = 'Не удалось очистить временный файл. Повторите позже.'
                continue
            t['materials'] = {}
            if t.get('discard') or len(self.tasks) > 32:
                self.tasks.pop(uid, None)

    def storage(self, clear=False):
        with self.lock:
            self.cleanup(clear)
            size = sum(f[0] for t in self.tasks.values() for f in t['materials'].values())
            value = dict(path=str(self.lab.workspace), cacheBytes=size, ttl=TTL, warning=self.warning,
                         **self.options)
        try:
            value['free'] = shutil.disk_usage(self.lab.workspace).free
        except OSError:
            value['free'] = None
        return value

    @contextmanager
    def lease(self, data):
        material = data.get('material', 'zip')
        ids = target(data)
        with self.lock:
            t = self.tasks[data['uid']]
            if (t['selection'] != ids or material not in FILES or t.get('discard')
                    or not self.intact(t, material) or t['state'] not in ('ready', 'working')):
                raise ValueError('Файл недоступен. Повторите подготовку.')
            t['users'] += 1
        try:
            args = self.selected(ids)
            if not t.get('live') and identity(args, t['kind']) != t['key']:
                with self.lock:
                    t['discard'] = True
                raise ValueError('Источники изменились. Повторите подготовку.')
            with self.lock:
                if t['state'] == 'ready' and not t.get('discard'):
                    self.touch(t)
            yield self.root/t['uid']/FILES[material]
        finally:
            with self.lock:
                t['users'] -= 1
                self.cleanup()

    def delivered(self, uid, material, count, started, ok):
        with self.lock:
            event = dict(uid=uid, material=material, bytes=count, started=started, ok=ok,
                         seconds=round(time.time()-started, 4))
            self.events.append(event)
            if t := self.tasks.get(uid):
                t['transfer'] = event

    def diagnostic(self, data):
        result = self.status(data)
        with self.lock:
            ids = {t['uid'] for t in result['jobs']}
            result['transfers'] = [e for e in self.events if e['uid'] in ids]
        return result

    def process(self, task):
        args = self.selected(task['selection'])
        live = args[1]['job']['status'] in ('running','paused') and args[1]['job']['attempt'] == args[2]
        if not live and identity(args, task['kind']) != task['key']:
            raise ValueError()
        self.root.mkdir(exist_ok=True, mode=0o700)
        if not directory(self.root):
            raise OSError()
        folder = self.root/task['uid']
        folder.mkdir(mode=0o700)
        (folder/MARKER).write_text(task['uid'])
        root, meta, attempt = args
        payload = json.dumps([str(root), meta, attempt, str(folder), task['kind']]).encode()
        with self.lock:
            if task['state'] != 'working':
                return
            child = self.child = subprocess.Popen(
                [sys.executable, '-B', str(Path(__file__).resolve())], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                stderr=subprocess.DEVNULL, creationflags=getattr(subprocess, 'BELOW_NORMAL_PRIORITY_CLASS', 0))
        result = None
        with child:
            try:
                with child.stdin:
                    child.stdin.write(payload)
                for line in child.stdout:
                    event = json.loads(line)
                    with self.lock:
                        if task['state'] != 'working':
                            return
                        task['progress'] = time.time()
                        if 'stage' in event:
                            transition(task, event['stage'])
                        elif 'material' in event:
                            task['materials'][event['material']] = event['stamp']
                        elif 'rows' in event or 'verified' in event:
                            for field in ('rows', 'files', 'verified'):
                                task[field] += event.get(field, 0)
                        elif 'result' in event:
                            result = event.pop('result')
                            task.update(event)
                        else:
                            task.update(event)
                if child.wait() or not result:
                    raise ValueError()
            finally:
                if child.poll() is None:
                    child.kill()
        if not task.get('live') and identity(self.selected(task['selection']), task['kind']) != task['key']:
            raise ValueError()
        with self.lock:
            if task['state'] != 'working':
                return
            if task['auto'] and (task['incomplete'] or not task['complete'] or task['report'] != 'ready'):
                raise ValueError()
            transition(task, 'Готово')
            task['materials']['zip'] = result
            task.update(state='ready', ended=time.time(), last=time.time())
            if task['kind']=='economy' and not task['incomplete'] and any(
                    old['auto'] and old['state']=='ready' and old['key']==task['key']
                    for old in self.tasks.values()):
                task['auto'] = True
            self.remember(task)
            for old in self.tasks.values():
                if (old is not task and old['state']=='ready' and old['key']==task['key']
                        and (old.get('incomplete') or not task['incomplete'])):
                    old['discard'] = True

    def run(self):
        while True:
            with self.lock:
                if self.closing:
                    return
                pending = self.pending
                self.pending = None
                if not pending:
                    self.cleanup()
                    queued = [t for t in self.tasks.values() if t['state'] == 'queued']
                    task = min(queued, key=lambda t: (t['auto'] and t['requests']==1, t['started']), default=None)
                    if task is None or task['auto'] and task['requests']==1 and self.lab.active:
                        self.lock.wait(1 if task else 60)
                        continue
                    task['state'] = 'working'
                    self.running = task['uid']
                    transition(task, 'Проверка источников')
            if pending:
                try:
                    self.request(pending, auto=True)
                except Exception as error:
                    self.warning = reason(error)
                continue
            try:
                with self.analysis_slot:
                    self.process(task)
            except Exception as error:
                with self.lock:
                    if task['state'] != 'cancelled':
                        transition(task, 'Ошибка')
                        task.update(state='failed', ended=time.time())
                        task.setdefault('error', reason(error))
                        task.setdefault('exception', type(error).__name__)
            finally:
                with self.lock:
                    self.child = self.running = None
                    self.cleanup()

    def close(self):
        with self.lock:
            self.closing = True
            for t in self.tasks.values():
                self.cancel(t, 'Остановка лаборатории')
            self.lock.notify()
        self.thread.join()


if __name__ == '__main__':
    sys.exit(worker())
