#!/usr/bin/env python3
"""Один обычный прогон экономики города и, по флагу, пауза/остановка.
Это проверка лаборатории, не вывод о балансе. Godot не нужен.
Author: Шелестов Максим Евгеньевич.
"""
import argparse
import json
import time
import zipfile
from pathlib import Path

from research_analysis import capture
from research_city_report import CANONICAL, load_json, report
from research_experiment import extract_run
from research_industry import INDICATORS
from research_lab import Lab, checkpoint_path, economy_source, read
from research_lab_presets import city_plan, city_timeout, living_plans, LIVING_PROFILE


def wait_until(predicate, seconds, message):
    start = time.monotonic()
    while time.monotonic() - start < seconds:
        if predicate():
            return
        time.sleep(0.05)
    raise AssertionError(message)


def progress_of(lab, key, job):
    attempt = job['attempt'] or 1
    path = lab.workspace/key/'runs'/job['id']/str(attempt)/'run-progress.json'
    if not path.is_file():
        return None
    try:
        return json.loads(path.read_text(encoding='utf-8'))
    except json.JSONDecodeError:
        return None


def check_export_clock(folder):
    """Проверяем первое измерение экспорта и итог, включая случаи без полного окна."""
    with (folder/'performance.jsonl').open(encoding='utf-8') as history:
        first = next(row for row in map(json.loads, history) if row['status'] == 'exporting')
    final = read(folder/'run-progress.json')
    if final['status'] != 'completed' or final['exportSeconds'] <= 0 or final['simulationSeconds'] <= 0:
        raise AssertionError('Нет раздельной длительности моделирования и экспорта')
    for key in ('tick', 'simulationSeconds', 'ticksPerSecond', 'ticksPerSecond30', 'ticksPerSecond60'):
        if final.get(key) != first.get(key):
            raise AssertionError('Во время выгрузки изменилось измерение ' + key)
    return {key: final.get(key) for key in ('simulationSeconds', 'exportSeconds', 'ticksPerSecond30', 'ticksPerSecond60')}


def run_city(workspace, ticks):
    plan = city_plan(ticks=ticks)
    plan['timeoutSeconds'] = city_timeout(ticks)  # Предохранитель CI остаётся явным.
    lab = Lab(workspace)
    key = lab.enqueue(plan)
    lab.start()
    lab.thread.join(plan['timeoutSeconds'] + 60)
    if lab.thread is not None and lab.thread.is_alive():
        lab.pause()
        raise AssertionError('Прогон не завершился за отведённый предохранитель')
    series = next(item for item in lab.series if item['id'] == key)
    job = series['jobs'][0]
    if job['status'] != 'succeeded':
        raise AssertionError(job.get('error') or job['status'])
    resolved = load_json(lab.workspace/job['result']/'resolved-settings.json')
    actors = [c['state']['settings'] for c in resolved['controllers']]
    if (resolved['horizon'] != plan['ticks'] or resolved['seed'] != plan['seeds'][0]
            or resolved['economy']['id'] != plan['economy'] or plan['electionPolicy']['human'] != 'algorithmic'
            or sorted(a['actorId'] for a in actors) != list(range(1, plan['ordinaryNpcCount']+2))
            or any(a['difficulty'] != plan['ordinaryDifficulty'] for a in actors)):
        raise AssertionError('Итоговые настройки Runner отличаются от настроек нового исследования')
    return check_city_result(lab.workspace, key, job, ticks)


def check_city_result(workspace, key, job, ticks):
    folder = workspace/job['result']
    # Large output documents use the same reader as the city report. Keep
    # the 2 MiB guard on laboratory inputs and control documents.
    summary = load_json(folder/'summary.json')
    if not summary or summary.get('status') != 'succeeded' or summary.get('tick') != ticks:
        raise AssertionError('Итог не подтверждает завершение заданного числа тиков')
    final = load_json(folder/'final-state.json')
    treasury = next(item['balanceMinor'] for item in final['accounts'] if item['kind'] == 'Treasury')
    lines = (folder/'metrics.csv').read_text(encoding='utf-8').splitlines()
    if lines[0] != CANONICAL:
        raise AssertionError('Заголовок metrics.csv изменился')
    cells = lines[-1].split(',')
    if int(cells[2]) != job['metrics']['payrollMinor']:
        raise AssertionError('В фонде оплаты труда не учтены средства, потраченные жителями')
    if int(cells[3]) != treasury:
        raise AssertionError('Колонка treasury_minor не равна балансу счёта казны')
    document = read(folder/'metrics-format.json')
    if document.get('version') != 1 or document.get('treasuryColumn') != 'treasury_minor':
        raise AssertionError('metrics-format.json не подтверждает колонку казны')
    data = report(folder)
    if not data['complete'] or data['treasuryBalanceMinor'] != treasury:
        raise AssertionError('Отчёт не совпал с итоговым счётом казны')
    if data['population'] is None or data['municipalMinor'] is None:
        raise AssertionError('public-economy.json не попал в отчёт')
    manifest = read(folder/'manifest.json')
    if manifest.get('economyProfileId') != 'real-economy-v1-6':
        raise AssertionError('Обычная партия взяла не текущий профиль экономики')
    definition = read(folder/'scenario.json')
    if definition.get('id') != 'long_tract_v3' or definition.get('economyProfileId') != manifest['economyProfileId']:
        raise AssertionError('В готовой партии потеряна стандартная карта или экономика')
    if len(definition['startingSpecializationRoster']) != 4 or not any('ProvincialSupportAccepted' in line for line in (folder/'events.jsonl').open(encoding='utf-8')):
        raise AssertionError('В текущем профиле не подтверждены специализация и стартовая поддержка')
    if not (folder/'economy-samples.jsonl').is_file():
        raise AssertionError('Обычная запись не сохранила срезы экономики')
    logs = list((workspace/key/'checks').glob(job['id'] + '-a' + str(job['attempt']) + '.stdout.log'))
    if not logs:
        raise AssertionError('Журнал stdout попытки не сохранён')
    return dict(ticks=ticks, treasuryMinor=treasury, population=data['population'], municipalMinor=data['municipalMinor'],
                activeProductions=data['activeProductions'], constructed=data['buildings']['constructed'],
                existing=data['buildings']['existing'], profile=manifest['economyProfileId'], scenario=definition['id'],
                timing=check_export_clock(folder))


def check_partial(lab, key, job, expected):
    snapshot = capture(lab, key, job['id'], job['attempt'])
    target = lab.workspace/(expected+'.zip')
    with target.open('wb') as stream:
        snapshot.package(stream)
    with zipfile.ZipFile(target) as archive:
        manifest = json.loads(archive.read('manifest.json'))
        if (archive.testzip() or manifest['attemptComplete'] or manifest['status'] != expected
                or not archive.read('report.md').strip() or snapshot.prefix+'run-progress.json' not in archive.namelist()):
            raise AssertionError(('Недостаточно данных для разбора остановки', manifest['issues']))


def pause_city(workspace):
    plan = city_plan(name='city-pause', title='Пауза экономики', ticks=5000)
    lab = Lab(workspace, interactive=True)
    key = lab.enqueue(plan)
    lab.start()
    series = next(item for item in lab.series if item['id'] == key)
    job = series['jobs'][0]
    try:
        wait_until(lambda: job['status'] == 'running' and (progress_of(lab, key, job) or {}).get('tick', 0) >= 1, 180,
                   'Прогон не дошёл до первого тика')
        lab.views.control(key, 'paused')
        wait_until(lambda: (progress_of(lab, key, job) or {}).get('status') == 'paused', 30, 'Пауза прогона не видна в heartbeat')
        frozen = progress_of(lab, key, job)['tick']
        time.sleep(1)
        held = progress_of(lab, key, job)
        if held['tick'] != frozen or held['status'] != 'paused':
            raise AssertionError('Во время паузы тик продолжил идти')
        check_partial(lab, key, job, 'paused')
        lab.views.control(key, 'running')
        wait_until(lambda: (progress_of(lab, key, job) or {}).get('status') in ('running', 'voting', 'exporting'), 30,
                   'Прогон не продолжился после паузы')
        lab.views.control(key, 'cancelled')
        lab.thread.join(120)
        if job['status'] != 'cancelled':
            raise AssertionError(job.get('error') or job['status'])
        summary = load_json(lab.workspace/job['result']/'summary.json')
        if summary.get('status') != 'cancelled':
            raise AssertionError('Остановленный прогон не записан как cancelled')
        check_partial(lab, key, job, 'cancelled')
        if lab.compare([key])['groups'][0]['complete'] != 0:
            raise AssertionError('Неполный прогон попал в статистику')
        if not checkpoint_path(lab.workspace/job['result']).is_file():
            raise AssertionError('Остановка не сохранила контрольную точку')
    finally:
        if job['status'] == 'running':
            try:
                lab.views.control(key, 'cancelled')
            except ValueError:
                pass
        lab.pause()
        if lab.thread is not None:
            lab.thread.join(60)


def timeout_city(workspace):
    """Настоящие Runner, родитель и артефакты после исчерпания активного времени."""
    plan = city_plan(name='city-timeout', ticks=10000)
    plan['timeoutSeconds'] = 10
    lab = Lab(workspace, interactive=True)
    key = lab.enqueue(plan)
    job = lab.views.series(key)['jobs'][0]
    lab.start()
    thread = lab.thread
    if thread is not None:
        thread.join(155)
    if job['status'] != 'timeout':
        raise AssertionError(job.get('error') or job['status'])
    result = lab.workspace/job['result']
    progress = read(result/'run-progress.json')
    receipt = read(lab.workspace/key/'checks'/f"{job['id']}-a{job['attempt']}.json")
    if receipt['exit_code'] != 124 or receipt['forced'] or not receipt['timed_out']:
        raise AssertionError('Нет подтверждения штатной остановки по лимиту')
    if progress['status'] != 'timeout' or load_json(result/'summary.json')['status'] != 'timeout':
        raise AssertionError('Статус лимита потерян при выгрузке')
    if not checkpoint_path(result).is_file() or progress.get('checkpointTick') != progress['tick']:
        raise AssertionError('Не найдена точка на последнем завершённом тике')
    if lab.compare([key])['groups'][0]['complete']:
        raise AssertionError('Частичный результат попал в статистику')
    return progress['tick']


def check_versions(lab, key):
    """Сверяем выгрузку каждой попытки с её показателями в очереди и в мастере сравнения."""
    series = lab.views.series(key)
    jobs = series['jobs']
    if [job['status'] for job in jobs] != ['succeeded', 'succeeded']:
        raise AssertionError([(job['status'], job.get('error')) for job in jobs])
    pairs = lab.compare([key])['pairedRightMinusLeft']
    if len(pairs) != 1 or pairs[0]['independentSeeds'] != 1:
        raise AssertionError('Нет сопоставимой пары по общему seed')
    attempts = []
    for job in jobs:
        folder = lab.workspace/job['result']
        profile = read(folder/'manifest.json')['economyProfileId']
        summary = load_json(folder/'summary.json')
        if profile != job['factors']['profile'] or summary['tick'] != series['plan']['ticks']:
            raise AssertionError('Профиль или длительность попытки расходятся с планом')
        snapshot = capture(lab, key, job['id'], job['attempt'])
        target = lab.workspace/(job['id']+'.zip')
        with target.open('wb') as stream:
            snapshot.package(stream)
        with zipfile.ZipFile(target) as archive:
            manifest = json.loads(archive.read('manifest.json'))
            if archive.testzip() or manifest['incomplete'] or snapshot.prefix+'economy-diagnostics.json' not in archive.namelist():
                raise AssertionError(('Неполный ZIP', manifest['unavailable'], manifest['issues']))
            text = archive.read('report.md').decode()
            totals = json.loads(archive.read('analysis.json'))['industrial']['totals']
            if not all(name in text for name in ('Рынок труда','Загрузка и производительность','Сбыт и затраты',
                                                  'Денежный баланс','Расчёты за товары')):
                raise AssertionError('Таблицы промышленности отсутствуют в Markdown')
        if totals['errorMinor'] or totals['moneyMinor'] != sum(a['balanceMinor'] for a in load_json(folder/'final-state.json')['accounts']):
            raise AssertionError('Расхождение итогового денежного баланса')
        if profile == 'real-economy-v1-3' and ('Бюджет жителей' not in text or
                totals['residentPaidMinor'] + totals['wageBalanceMinor'] != totals['payrollMinor']):
            raise AssertionError('Расхождение зарплат и бюджета жителей')
        for metric, field in [('all_money_minor','moneyMinor'),('resident_budget_minor','budgetMinor')]:
            chart = lab.views.chart(key, job['id'], job['attempt'], metric=metric, last=summary['tick'])
            if int(chart['rows'][-1][metric]) != totals[field]:
                raise AssertionError('Не совпал итог графика '+metric)
        values = extract_run(folder, list(INDICATORS))['metrics']
        for field in INDICATORS:
            if not values[field] == totals[field] == job['metrics'][field]:
                raise AssertionError('Расхождение результатов в ZIP, очереди и мастере по полю '+field)
        if totals['outputUnits'] != job['metrics']['producedUnits'] or totals['payrollMinor'] != job['metrics']['payrollMinor']:
            raise AssertionError('Окна диагностики не совпали с выпуском или фондом оплаты труда из итогового состояния')
        attempts.append(dict(profile=profile, stateHash=summary['stateHash'], controllerStateHash=summary['controllerStateHash'],
                             package=manifest['packageState'], entries=len(manifest['files']), totals=totals))
    return dict(plan=series['plan'], binaries=series['binaries'], inputs=series['inputs'], attempts=attempts)


def run_versions(workspace, ticks):
    lab = Lab(workspace)
    profile = read(economy_source(dict(city_plan(), economy=LIVING_PROFILE), workspace))
    plan = next(item for item in living_plans(profile)[0] if item['id']=='e55-versions')
    plan.update(ticks=ticks, seeds=[42], timeoutSeconds=city_timeout(ticks))
    key = lab.enqueue(plan)
    lab.start()
    lab.thread.join(2*plan['timeoutSeconds']+120)
    # Повторно открываем лабораторию. Измерения восстанавливаются из истории.
    return check_versions(Lab(workspace), key)


def run_surfaces(workspace, ticks):
    lab = Lab(workspace)
    profile = read(economy_source(dict(city_plan(), economy=LIVING_PROFILE), workspace))
    plan = next(item for item in living_plans(profile)[0] if item['id']=='e55-road')
    plan.update(ticks=ticks, seeds=[42], timeoutSeconds=city_timeout(ticks))
    key = lab.enqueue(plan)
    lab.start()
    lab.thread.join(4*plan['timeoutSeconds']+120)
    layouts, attempts = [], []
    for job in lab.views.series(key)['jobs']:
        if job['status'] != 'succeeded':
            raise AssertionError((job['status'],job.get('error')))
        folder = workspace / job['result']
        layout = read(folder/'scenario.json')['layout']
        surface = layout.pop('mainRoadSurface')
        if surface != job['factors']['map.mainRoadSurface'] or not layout['mainRoadCells']:
            raise AssertionError('Вариант покрытия не совпал с паспортом карты')
        layouts.append(layout)
        summary = load_json(folder/'summary.json')
        chart = lab.views.chart(key, job['id'], job['attempt'], metric='steel_price_minor', last=summary['tick'])
        price = load_json(folder/'economy-diagnostics.json')['industrial']['windows'][-1]['living']['imports']['steel']['priceMinor']
        if summary['tick'] != ticks or int(chart['rows'][-1]['steel_price_minor']) != price:
            raise AssertionError('Обрыв прогона или некорректная цена на графике')
        attempts.append(dict(surface=surface, stateHash=summary['stateHash'], steelPriceMinor=price))
    if (len(attempts) != 4 or {r['surface'] for r in attempts} != {'Dirt','OldRoad','Improved','Highway'}
            or any(row != layouts[0] for row in layouts)):
        raise AssertionError('Поверхность изменила геометрию испытательной карты')
    return dict(plan=plan, attempts=attempts)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--ticks', type=int, default=120)
    parser.add_argument('--pause', action='store_true')
    study = parser.add_mutually_exclusive_group()
    study.add_argument('--surfaces', action='store_true', help='Сверить четыре покрытия по сохранённым картам Runner')
    study.add_argument('--versions', action='store_true', help='Сравнить 1.2 и 1.3 на seed 42 и проверить два ZIP')
    args = parser.parse_args()
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    if args.surfaces:
        result = run_surfaces(output/'surfaces', args.ticks)
    elif args.versions:
        result = run_versions(output/'versions', args.ticks)
    else:
        result = run_city(output/'study', args.ticks)
    if args.pause:
        pause_city(output/'pause')
        result['pauseCancel'] = True
        result['timeoutTick'] = timeout_city(output/'timeout')
    (output/'gate.json').write_text(json.dumps(dict(status='succeeded', **result), ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    print('City laboratory check passed', flush=True)


if __name__ == '__main__':
    main()
