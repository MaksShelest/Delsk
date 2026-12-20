"""Экспорт и офлайн-пересчёт исследовательской серии по исходным данным."""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import platform
import shutil
import sys
import zipfile

from research_lab import read_metadata, write

MAX_BYTES = 2 * 1024**3
MAX_FILES = 40000
MAX_INDEX = 20 * 1024**2
BLOCK = 1024**2
EXCLUDED_RUN = {'decisions.jsonl', 'decisions.jsonl.gz', 'decisions.dag.zip', 'world-frames.jsonl', 'world-index.jsonl'}
CORE_EVIDENCE = ('summary.json', 'manifest.json', 'scenario.json', 'controllers.json', 'final-state.json',
                 'ledger.jsonl', 'events.jsonl', 'commands.jsonl', 'public-economy.json', 'labor.csv', 'agents.csv')


def environment():
    return dict(python=platform.python_version(), system=platform.system(), release=platform.release(),
                architecture=platform.machine())


def valid_name(name):
    parts = PurePosixPath(name).parts
    return (bool(parts) and not name.startswith('/') and '\\' not in name and ':' not in name and
            not any(part in ('..', '.') or part.endswith((' ', '.')) for part in parts) and
            '/'.join(parts) == name)


def digest_copy(source, target, limit):
    digest = hashlib.sha256()
    size = 0
    while data := source.read(BLOCK):
        size += len(data)
        if size > limit:
            raise ValueError('Размер исходных данных превысил лимит')
        digest.update(data)
        target.write(data)
    return dict(bytes=size, sha256=digest.hexdigest())


def create(folder, series, stream):
    folder = Path(folder).resolve()
    if any(job['status'] == 'running' for job in series['jobs']):
        raise ValueError('Дождитесь завершения активного прогона')
    candidates = []
    attempt_bytes = {}
    for path in sorted(folder.rglob('*')):
        if path.is_symlink() or not path.resolve().is_relative_to(folder):
            raise ValueError('Unexpected link in experiment')
        if not path.is_file():
            continue
        name = path.relative_to(folder).as_posix()
        components = name.split('/')
        root = components[0]
        if root == 'runs' and len(components) >= 4:
            attempt = '/'.join(components[:3])
            attempt_bytes[attempt] = attempt_bytes.get(attempt, 0) + path.stat().st_size
        if (name in ('plan.json', 'summary.json', 'summary.csv', 'commands.jsonl') or
            root == 'inputs' and path.suffix == '.json' or
            root in ('validation', 'checks') and path.suffix in ('.log', '.json') or
            root == 'analysis' and path.name in ('statistics.json', 'report.md', 'report.html', 'runs.csv', 'summary.csv') or
            root == 'runs' and path.suffix in ('.json', '.jsonl', '.csv') and path.name not in EXCLUDED_RUN):
            candidates.append((name, path))
    if len(candidates) > MAX_FILES or sum(path.stat().st_size for _, path in candidates) > MAX_BYTES:
        raise ValueError('Разбейте серию на меньшие серии. Лимит пакета 2 ГиБ и 40 000 файлов.')
    if any(not valid_name(name) for name, _ in candidates):
        raise ValueError('Некорректное имя файла эксперимента')
    total = 0
    index = {}
    archived_paths = {name for name, _ in candidates}
    series_name = 'series.json'
    series_bytes = json.dumps(series, ensure_ascii=False, allow_nan=False, indent=2).encode('utf-8')
    with zipfile.ZipFile(stream, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=4) as archive:
        archive.writestr(series_name, series_bytes)
        index[series_name] = dict(bytes=len(series_bytes), sha256=hashlib.sha256(series_bytes).hexdigest())
        total += len(series_bytes)
        for name, path in candidates:
            with path.open('rb') as raw, archive.open(name, 'w', force_zip64=True) as packed:
                row = digest_copy(raw, packed, MAX_BYTES - total)
            total += row['bytes']
            index[name] = row
        missing = {}
        for job in series['jobs']:
            if not job.get('result'):
                continue
            prefix = PurePosixPath(job['result'])
            if not valid_name(prefix.as_posix()) or prefix.parts[0] != series['id']:
                raise ValueError('Некорректный путь прогона')
            relative = PurePosixPath(*prefix.parts[1:])
            expected = ('hiring-summary.json', 'hiring-journal.jsonl') if 'hiring' in job else CORE_EVIDENCE
            if 'candidateTrace' in job:
                expected += ('candidate-trace.jsonl','candidate-trace-index.json')
            absent = [name for name in expected if (relative/name).as_posix() not in archived_paths]
            if absent:
                missing[job['id']] = absent
        manifest = dict(version=1, series=series['id'], commit=series.get('commit') if series.get('commitVerified') else None,
                        commitVerified=bool(series.get('commitVerified')), seeds=series['plan']['seeds'],
                        runtimeEnvironment=series.get('environment'), archiveEnvironment=environment(),
                        missingLatestAttemptFiles=missing, originalAttemptBytes=attempt_bytes, omitted=sorted(EXCLUDED_RUN | {'checkpoints', 'results.zip'}),
                        recalculate='python scripts/research_evidence.py recalculate evidence.zip NEW_WORKSPACE',
                        participantAnalytics='python scripts/research_actor.py RUN --actor ID',
                        replay='dotnet Research.Runner.dll --scenario RUN/scenario.json --replay RUN/commands.jsonl --research-modifications RUN/research-modifications.json --ticks FINAL_TICK --output NEW_DIRECTORY',
                        files=index)
        metadata = json.dumps(manifest, ensure_ascii=False, indent=2).encode('utf-8')
        if len(metadata) > MAX_INDEX:
            raise ValueError('Индекс исследовательского пакета слишком велик')
        archive.writestr('evidence-index.json', metadata)


def recalculate(source, workspace):
    workspace = Path(workspace).resolve()
    if workspace.exists():
        raise ValueError('Для офлайн-пересчёта укажите новый каталог')
    with zipfile.ZipFile(source) as archive:
        names = archive.namelist()
        if (len(names) > MAX_FILES + 2 or len(names) != len(set(names)) or not all(map(valid_name, names)) or
                'evidence-index.json' not in names or archive.getinfo('evidence-index.json').file_size > MAX_INDEX):
            raise ValueError('Некорректный индекс исследовательского пакета')
        index = json.loads(archive.read('evidence-index.json'))
        key, rows = index['series'], index['files']
        if (index['version'] != 1 or not valid_name(key) or '/' in key or
                set(names) != set(rows) | {'evidence-index.json'} or
                sum(archive.getinfo(name).file_size for name in rows) > MAX_BYTES):
            raise ValueError('Состав пакета или размеры не совпадают')
        folder = workspace / key
        workspace.mkdir(parents=True)
        try:
            for name, expected in rows.items():
                target = folder / name
                target.parent.mkdir(parents=True, exist_ok=True)
                with archive.open(name) as packed, target.open('xb') as raw:
                    actual = digest_copy(packed, raw, expected['bytes'])
                if actual != expected:
                    raise ValueError('Контрольный хеш не совпадает для ' + name)
            return analyze(workspace, folder, index)
        except Exception:
            shutil.rmtree(workspace)
            raise


def analyze(workspace, folder, index):
    from research_lab import measure
    from research_hiring import measure as measure_hiring
    series = read_metadata(folder/'series.json')
    if series['id'] != folder.name:
        raise ValueError('Идентификатор серии не совпадает с индексом')
    outcomes = []
    for job in series['jobs']:
        relative = job.get('result')
        if relative and (not valid_name(relative) or not (workspace / relative).is_relative_to(folder)):
            raise ValueError('Некорректный путь прогона')
        outcome = {name: job.get(name) for name in ('id', 'seed', 'repeat', 'status', 'error')}
        if job['status'] == 'succeeded' and relative:
            try:
                recalculate_metrics = measure_hiring if 'hiring' in job else measure
                job['metrics'] = recalculate_metrics(workspace/relative)
                attempt = '/'.join(PurePosixPath(relative).parts[1:])
                job['metrics']['originalFolderBytes'] = index.get('originalAttemptBytes', {}).get(attempt)
                outcome['metrics'] = job['metrics']
            except (OSError, KeyError, ValueError) as error:
                job.update(status='failed', error=str(error), metrics={})
                outcome['recalculationError'] = str(error)
        outcomes.append(outcome)
    result = dict(series=series['id'], commit=index.get('commit'), seeds=index['seeds'], outcomes=outcomes)
    if 'science' in series['plan']:
        from research_experiment import analyze_snapshot
        # Исходный компактный отчёт остаётся свидетельством. Пересчёт идёт в отдельной копии метаданных.
        original = folder/'analysis'
        if original.exists():
            original.rename(folder/'analysis-original')
        recalculated = analyze_snapshot(workspace, series, force=True)
        result['statistics'] = str(folder/'analysis'/'statistics.json')
        result['reportStatus'] = recalculated['status']
    target = workspace/'recalculated.json'
    write(target, result)
    return target


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=('pack', 'recalculate'))
    parser.add_argument('source', type=Path)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    try:
        if args.action == 'pack':
            series = read_metadata(args.source/'series.json')
            with args.output.open('xb') as stream:
                try:
                    create(args.source, series, stream)
                except Exception:
                    stream.close()
                    args.output.unlink()
                    raise
            print(args.output)
        else:
            print(recalculate(args.source, args.output))
    except (OSError, ValueError, KeyError, zipfile.BadZipFile) as error:
        print(str(error), file=sys.stderr)
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())
