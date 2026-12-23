"""Проверенные Runner точки для неизменяемого просмотра в Godot."""
import csv
import json
from pathlib import Path
import subprocess
import tempfile
import zipfile

from research_lab import read

CHECKPOINT_BYTES = 128 * 1024**2


def catalog(lab, key, job_id, attempt):
    series = lab.views.series(key)
    prefix = lab.views.attempt(key, job_id, attempt)
    job = next(item for item in series['jobs'] if item['id'] == job_id)
    try:
        index = read(lab.views.file(key, prefix+'/world-checkpoints/index.json'))
    except (OSError, ValueError):
        index = {}
    def installed(point):
        size = point.get('bytes')
        name = f"t{point.get('tick')}.checkpoint.json"
        if point.get('file') != name or type(size) is not int or not 1 <= size <= CHECKPOINT_BYTES:
            return False
        try:
            return lab.views.file(key, prefix+'/world-checkpoints/'+name).stat().st_size == size
        except (OSError, ValueError):
            return False
    points = [point for point in index.get('points', []) if installed(point)] if index.get('version') == 1 else []
    def recorded(name):
        try:
            return read(lab.views.file(key, prefix+'/'+name))
        except (OSError, ValueError):
            return {}
    progress = recorded('run-progress.json') or recorded('progress.json')
    final = recorded('summary.json')
    horizon = final.get('tick', progress.get('tick', points[-1]['tick'] if points else None))
    return dict(series=series.get('name') or series['plan']['id'], job=job_id, attempt=int(attempt),
                seed=str(job['seed']), horizon=horizon,
                researchMode=final.get('researchMode',progress.get('researchMode','scientific')),
                points=points, unavailable=index.get('unavailable', []),
                canReconstruct=bool(points and final.get('status') in ('succeeded','cancelled') and
                                    all((lab.views.folder(key)/prefix/name).is_file()
                                        for name in ('commands.jsonl','research-modifications.json','metrics.csv'))))


def recorded_point(lab, key, prefix, details, tick, temporary):
    from research_lab_launch import RUNNER
    earlier = [point for point in details['points'] if point['tick'] < tick]
    if not details['canReconstruct'] or not earlier or tick > details['horizon']:
        raise ValueError('Этот тик недоступен. Выберите сохранённую точку.')
    nearest = max(earlier, key=lambda point: point['tick'])
    if tick - nearest['tick'] > 5000:
        raise ValueError('До ближайшей контрольной точки больше 5000 тиков. Выберите сохранённую точку.')
    def owned(name):
        return lab.views.file(key, prefix+'/'+name)
    with owned('metrics.csv').open(encoding='utf-8', newline='') as stream:
        match = next((row for row in csv.DictReader(stream) if row['tick'] == str(tick)), None)
    sparse = (match and not match['state_hash'] and read(owned('manifest.json')).get('researchMode') == 'fast')
    if not match or not match['state_hash'] and not sparse:
        raise ValueError('Хеш выбранного тика отсутствует. Выберите сохранённую точку.')
    output = Path(temporary)/'checkpoint.json'
    try:
        result = subprocess.run(['dotnet',str(RUNNER),'--reconstruct-inspection',
                                str(owned('world-checkpoints/'+nearest['file'])),str(owned('commands.jsonl')),
                                str(owned('research-modifications.json')),str(tick),'fast' if sparse else match['state_hash'],str(output)],
                                capture_output=True, text=True, timeout=60)
    except subprocess.TimeoutExpired as error:
        raise ValueError('Восстановление превысило 60 секунд. Выберите сохранённый тик.') from error
    if result.returncode:
        raise ValueError('Не удалось точно восстановить этот тик. '+(result.stderr or '')[-400:])
    return output, result.stdout.strip() if sparse else match['state_hash']


def checkpoint(lab, key, prefix, details, tick, temporary):
    point = next((point for point in details['points'] if point['tick'] == tick), None)
    if point is None:
        return recorded_point(lab, key, prefix, details, tick, temporary)
    filename = f't{tick}.checkpoint.json'
    if point['file'] != filename:
        raise ValueError('Неизвестный файл точки')
    saved = lab.views.file(key, prefix+'/world-checkpoints/'+filename)
    if saved.stat().st_size != point['bytes'] or not 1 <= point['bytes'] <= CHECKPOINT_BYTES:
        raise ValueError('Размер контрольной точки изменился или превышает предел')
    return saved, point['stateHash']


def frame(lab, key, job, attempt, tick):
    from research_lab_launch import RUNNER
    details = catalog(lab, key, job, attempt)
    prefix = lab.views.attempt(key, job, attempt)
    with tempfile.TemporaryDirectory(prefix='delsk-frame-') as temporary:
        saved, digest = checkpoint(lab, key, prefix, details, tick, temporary)
        try:
            result = subprocess.run(['dotnet', str(RUNNER), '--inspect-frame', str(saved), str(tick), digest],
                                    capture_output=True, timeout=30)
        except subprocess.TimeoutExpired as error:
            raise ValueError('Чтение карты превысило 30 секунд. Выберите сохранённый тик.') from error
    if result.returncode or len(result.stdout) > 64 * 1024**2:
        raise ValueError('Карта не прошла проверку контрольной точки. '+result.stderr.decode(errors='replace')[-400:])
    value = json.loads(result.stdout)
    if value.get('tick') != tick or value.get('stateHash') != digest:
        raise ValueError('Карта не соответствует выбранному тику')
    return value | {'source': 'checkpoint', 'researchMode': details['researchMode'], 'recordedPoint': any(p['tick'] == tick for p in details['points'])}


def package(lab, key, job, attempt, tick, host):
    details = catalog(lab, key, job, attempt)
    prefix = lab.views.attempt(key, job, attempt)
    result = tempfile.TemporaryFile()
    try:
        with tempfile.TemporaryDirectory(prefix='delsk-inspection-') as temporary:
            saved, digest = checkpoint(lab, key, prefix, details, tick, temporary)
            try:
                manifest = json.loads(lab.views.file(key, prefix+'/manifest.json').read_text(encoding='utf-8'))
                hybrids = sum(c['kind'].startswith('hybrid-') for c in manifest.get('controllers', []))
            except (OSError, ValueError, KeyError):
                hybrids = None
            descriptor = dict(version=1, series=details['series'], job=job, attempt=int(attempt),
                              tick=tick, seed=details['seed'], stateHash=digest, lab=host, hybridNpcCount=hybrids)
            name = lab.views.series(key)['plan'].get('economyName')
            if isinstance(name, str) and 1 <= len(name.strip()) <= 120:
                descriptor['economyName'] = name.strip()
            with zipfile.ZipFile(result, 'w', compression=zipfile.ZIP_STORED) as archive:
                archive.write(saved, 'checkpoint.json')
                archive.writestr('inspection.json', json.dumps(descriptor, ensure_ascii=False))
        result.seek(0)
        return result
    except Exception:
        result.close()
        raise
