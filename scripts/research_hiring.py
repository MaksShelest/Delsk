"""Queue adapter for Runner's isolated hiring experiments."""
import copy
from pathlib import Path
import shutil
import time
import tempfile
import uuid

from research_lab import CLASSIC_ECONOMY, ROOT, digest, economy_source, fields, integer, read, write
from research_workspace import binary_hashes

MAP = 'scenarios/vnext/compact-valley-i6c8c.json'
PRESETS = {
    'discovery': 'Открытие правила',
    'boundaries': 'Границы знания',
    'change': 'Смена правила или действия конкурента',
}


def command(folder, job, output, validate=False):
    inputs = folder/'inputs'
    cmd = ['dotnet', str(ROOT/'src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'),
           '--hidden-hiring', str(inputs/'economy.json'), str(inputs/'scenario.json'),
           'validate' if validate else job['hiring']['preset'], str(job['seed']),
           str(job['hiring']['pairs']), str(output)]
    if (inputs/'ollama.json').is_file():
        cmd.extend(('--ollama', str(inputs/'ollama.json')))
    return cmd


def enqueue(lab, plan):
    fields(plan, ['version', 'hiring', 'seeds'], ['version', 'hiring', 'seeds'])
    hiring = plan['hiring']
    fields(hiring, ['preset', 'pairs', 'ollama'], ['preset', 'pairs'])
    if (not integer(plan['version'], 1, 1) or hiring['preset'] not in PRESETS or
            not integer(hiring['pairs'], 1, 5)):
        raise ValueError('Выберите пресет найма и бюджет от одной до пяти пар')
    seeds = plan['seeds']
    if (not isinstance(seeds, list) or not 1 <= len(seeds) <= 20 or
            any(not integer(s, 0, 2**64-1) for s in seeds) or len(set(seeds)) != len(seeds)):
        raise ValueError('Нужно от одного до двадцати различных целых seed')
    if 'ollama' in hiring:
        fields(hiring['ollama'], ['endpoint', 'model'], ['endpoint', 'model'])
        if any(not isinstance(value, str) or not 1 <= len(value) <= 120 for value in hiring['ollama'].values()):
            raise ValueError('Укажите локальный адрес Ollama и имя модели')
    preset = hiring['preset']
    plan = copy.deepcopy(plan) | dict(id='hiring-'+preset, title=PRESETS[preset], scenario=MAP, economy=CLASSIC_ECONOMY,
                                      factors=[], mode='ollama' if 'ollama' in hiring else 'algorithmic',
                                      ticks=290, repetitions=1, timeoutSeconds=7200 if 'ollama' in hiring else 180)
    jobs = [dict(id=f'hiring-s{seed}', arm='arm-0', seed=seed, repeat=0, factors={}, mode=plan['mode'],
                 ticks=plan['ticks'], hiring=hiring, status='queued', attempt=0) for seed in seeds]
    key = plan['id'] + '-' + uuid.uuid4().hex[:10]
    folder = lab.workspace/key
    with tempfile.TemporaryDirectory(prefix='.validate-hiring-', dir=lab.workspace) as temporary:
        stage = Path(temporary)
        profile = economy_source(dict(economy=CLASSIC_ECONOMY, ordinaryNpcCount=3), lab.workspace)
        (stage/'inputs').mkdir()
        shutil.copyfile(profile, stage/'inputs/economy.json')
        shutil.copyfile(ROOT/MAP, stage/'inputs/scenario.json')
        if 'ollama' in hiring:
            write(stage/'inputs/ollama.json', hiring['ollama'])
        code, _ = lab.executor('validate-hiring', 45, stage/'checks',
                               command(stage, jobs[0], stage/'unused', validate=True))
        if code:
            log = stage/'checks/validate-hiring.stderr.log'
            raise ValueError('Runner отклонил опыт найма: ' + (log.read_text(encoding='utf-8')[-3000:] if log.exists() else str(code)))
        folder.mkdir()
        shutil.copytree(stage/'inputs', folder/'inputs')
        shutil.copytree(stage/'checks', folder/'validation')
    write(folder/'plan.json', plan)
    from research_evidence import environment
    from research_lab_launch import runner_build
    build = runner_build(lab.workspace)
    series = dict(environment=environment(), id=key, name=plan['title'], archived=False, createdSeconds=int(time.time()), plan=plan, jobs=jobs,
                  commit=build['commit'], build=build, commitVerified=build['commit'] is not None, commitDirty=lab.commit_dirty, binaries=binary_hashes(),
                  inputs={p.relative_to(folder).as_posix(): digest(p) for p in (folder/'inputs').iterdir()})
    with lab.lock:
        lab.series.append(series)
        lab.save()
    return key


def measure(directory):
    report = read(directory/'hiring-summary.json')
    if report['version'] != 1 or report['status'] != 'succeeded' or not (directory/'hiring-journal.jsonl').is_file():
        raise ValueError('Неполный отчёт о найме')
    return dict(modelRequests=report['modelRequests'],
                **{f"{group['group']}.{metric}": group[metric] for group in report['groups']
                   for metric in ('accuracy', 'forecastMae', 'experiments', 'dataRequests', 'confidentErrorRate',
                                  'diagnosisAccuracy', 'falseAlarms', 'recoveryTicks', 'uniqueForecastMae', 'informativeHoldoutCells',
                                  'tiedHoldoutCells', 'impossibleHoldoutForecasts') if metric in group})
