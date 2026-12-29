#!/usr/bin/env python3
"""P58 local research queue. All simulation/validation is in the existing C# runner.
Author: Шелестов Максим Евгеньевич.
"""
from research_catalog import BASIC, CLASSIC, GENERATIONS, IDS, LEGACY, MARKET_STYLES, STRATEGY_GENERATIONS, STRATEGY_ECONOMIES
import argparse
import copy
import hashlib
import itertools
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import research_resources as resources
import time
import uuid

from analyze_paired_series import spread
from research_lab_launch import configure_text_io, runner_build, say
from run_research_series import runner_command, run_checked
configure_text_io()

ROOT = Path(__file__).resolve().parents[1]
MAX_TIMEOUT = 14400
ORDINARY_TICKS = 1_000_000


def unique(pairs):
    out = {}
    for k, v in pairs:
        if k in out:
            raise ValueError('Duplicate JSON field: ' + k)
        out[k] = v
    return out


def read(path):
    if path.stat().st_size > 2 * 1024 * 1024:
        raise ValueError('Input exceeds 2MiB')
    return json.loads(path.read_text(encoding='utf-8-sig'), object_pairs_hook=unique)


def current_profile(catalog):
    """Только явно выпущенная игровая версия может стать стандартом для нового мира."""
    if any(len({row[field] for row in catalog}) != len(catalog) for field in ('id', 'key')):
        raise ValueError('Повтор идентификатора в каталоге экономики')
    playable = [row for row in catalog if 'choice' in row]
    if (len({row['choice'] for row in playable}) != len(playable)
            or any(type(p['choice']) is not int or p['choice'] < 0 or
                   p['status'] not in ('current', 'historical') and
                   not (p['status']=='research' and p['id'] in ('real-economy-v1-16','real-economy-v1-17','real-economy-v1-18','real-economy-v1-19','real-economy-v1-20','real-economy-v1-21')) or not p.get('export') for p in playable)):
        raise ValueError('Некорректный игровой профиль в каталоге экономики')
    current = [row for row in catalog if row['status'] == 'current']
    if len(current) != 1 or 'choice' not in current[0]:
        raise ValueError('В каталоге должна быть ровно одна актуальная игровая экономика')
    return current[0]


PROFILE_CATALOG = read(ROOT/'config/vnext/economy-catalog.json')
CURRENT_PROFILE = current_profile(PROFILE_CATALOG)
CURRENT_ECONOMY = CURRENT_PROFILE['key']
LAB_PROFILE, = (row for row in PROFILE_CATALOG if row.get('labCurrent'))
# Старый ключ планов навсегда закреплён за исходным контролем I6-C8D.
CLASSIC_ECONOMY = 'ordinary-current'
ORDINARY_PROFILES = {p['key']: p['export'] for p in PROFILE_CATALOG if 'export' in p}
REBALANCING_PROFILES = tuple(p['export'] for p in PROFILE_CATALOG if p['status'] == 'diagnostic')


def profile_label(key_or_id):
    return next((p['name'] for p in PROFILE_CATALOG
                 if key_or_id in (p['id'], p['key'], p.get('source')) and key_or_id), key_or_id)


# Deliberately narrow scalar surface; catalogues/geometry stay in source profiles.
FACTORS = {
    'npc.difficulty': ['Easy', 'Medium', 'Hard'],
    'npc.productionPolicy': ['control', 'continuous-production-v1', 'demand-liquidity-v2', 'strategic-medium-v1'],
    'world.rebalance': ['control', *REBALANCING_PROFILES],
    'model.selection': ['ranked-control', 'llm'],
    'npc.negotiationsEnabled': [True, False],
    'npc.tradeEnabled': [True, False],
    'npc.politicsEnabled': [True, False],
    'npc.logisticsEnabled': [True, False],
    'npc.cashReserveMinor': [0, 3000, 6000],
    'npc.maximumWageMinor': [35, 50, 75],
    'world.startingCashMinor': [0, 20000],
    'world.population': [100, 200],
    'world.labor.mobilityNumerator': [1, 2],
    'world.rules.wageAttractionExponent': [1, 3],
    'world.capitalDemand.bootstrapBaseBudgetMinor': [30000, 60000],
    'world.capitalDemand.demandNumerator': [10, 11],
}
# Не попадают в общий каталог расширенного режима: мастер научных опытов проверяет их сам.
EXTRA_FACTORS = {
    'npc.generation': list(GENERATIONS),
    'npc.baseWageMinor': [15],
    'ordinary.npcCount': [3],
}
DEFAULT = dict(version=1, id='negotiations-paired', scenario='scenarios/presentation-map-one-v3.json',
               economy='config/economy.json', controllers='scenarios/baseline-controllers.json',
               ticks=600, seeds=[42, 43, 44], repetitions=1, mode='algorithmic',
               factors=[dict(path='npc.negotiationsEnabled', values=[True, False])])


def read_metadata(path):
    """Owned persistent queue/results, not an input plan. Preserve duplicate-field validation."""
    return json.loads(path.read_text(encoding='utf-8-sig'), object_pairs_hook=unique)


def write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix(path.suffix + '.' + uuid.uuid4().hex + '.tmp')
    temporary.write_text(json.dumps(data, ensure_ascii=False, indent=2, allow_nan=False) + '\n', encoding='utf-8')
    os.replace(temporary, path)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def integer(n, low, high):
    return type(n) is int and low <= n <= high


def fields(value, allowed, required=()):
    if not isinstance(value, dict) or set(value) - set(allowed) or set(required) - set(value):
        raise ValueError('Missing/unknown fields: ' + ', '.join(allowed))


def validate_election_policy(policy):
    keys = ['human', 'ballot', 'continueAfterVictory']
    fields(policy, keys, keys)
    if policy['human'] not in ('algorithmic','ballot-only') or type(policy['continueAfterVictory']) is not bool or not (
        policy['ballot'] in ('self', 'off') or integer(policy['ballot'], 2, 11)):
        raise ValueError('Неверная политика выборов')


def values(factor):
    fields(factor, ['path', 'values', 'range'], ['path'])
    key = factor['path']
    catalog = FACTORS.get(key) or EXTRA_FACTORS.get(key)
    if catalog is None or ('values' in factor) == ('range' in factor):
        raise ValueError('Use one supported factor and exactly one of values/range')
    if 'range' in factor:
        r = factor['range']
        fields(r, ['start', 'stop', 'step'], ['start', 'stop', 'step'])
        if not all(integer(r[k], 0, 10**9) for k in r) or r['step'] <= 0 or r['start'] > r['stop']:
            raise ValueError('Invalid inclusive integer range')
        if (r['stop'] - r['start']) // r['step'] > 31:
            raise ValueError('At most 32 values per factor')
        result = list(range(r['start'], r['stop'] + 1, r['step']))
    else:
        result = factor['values']
    if not isinstance(result, list) or not 1 <= len(result) <= 32 or len({json.dumps(v) for v in result}) != len(result):
        raise ValueError('Use 1..32 distinct scalar values')
    exemplar = catalog[0]
    if any(type(v) is not type(exemplar) or isinstance(v, str) and v not in catalog or
           type(v) is int and not integer(v, 0, 10**9) for v in result):
        raise ValueError('Invalid factor value type/range: ' + key)
    return result


def source(path, workspace):
    if not isinstance(path, str):
        raise ValueError('Input path must be text')
    p = (ROOT / path).resolve()
    if not (p.is_relative_to(ROOT) or p.is_relative_to(workspace)) or p.suffix != '.json':
        raise ValueError('Inputs must be JSON inside the repository or lab workspace')
    return p


def economy_source(plan, workspace):
    if plan['economy'] not in ORDINARY_PROFILES:
        return source(plan['economy'], workspace)
    if 'ordinaryNpcCount' not in plan or 'economyData' in plan:
        raise ValueError('Текущий профиль предназначен для обычной партии')
    runner = ROOT/'src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'
    if not runner.is_file():
        raise ValueError('Текущий профиль вычисляет Research.Runner. Сначала запустите ResearchLab.cmd.')
    cache = workspace/'.ordinary-profiles'
    cache.mkdir(parents=True, exist_ok=True)
    base = ROOT/'config/vnext/economy.i4-mobile-equipment.json'
    name = ORDINARY_PROFILES[plan['economy']]
    test=(plan.get('opening') or {}).get('industrialTrial')
    if test is not None:
        if name!='real-v1-17' or test not in ('F','P1','P2','P3','H'):
            raise ValueError('Вариант промышленного развития требует профиль 1.17')
        if test!='F':
            name+='-'+test.lower()
    from research_lab_launch import runner_digest
    # Влияют все сборки, включая Simulation.Core. Короткий ключ не превышает лимит пути Windows.
    identity = (runner_digest(runner), digest(base), digest(ROOT/'config/vnext/economy-catalog.json'), name)
    key = hashlib.sha256(json.dumps(identity).encode()).hexdigest()
    profile = cache/(key + '.json')
    if not profile.exists():
        with tempfile.TemporaryDirectory(dir=cache) as temporary:
            run = subprocess.run(['dotnet', str(runner), '--export-i6c8-profiles', str(base), temporary, name],
                                 timeout=60, capture_output=True, text=True)
            if run.returncode:
                raise ValueError('Не удалось получить профиль обычной игры: ' + run.stderr.strip())
            exported = Path(temporary)/(name + '.json')
            if not exported.is_file():
                raise ValueError('Сборка Runner не экспортирует выбранный профиль. Обновите лабораторию.')
            os.replace(exported, profile)
    return profile


def scalar(document, path, value):
    node = document
    parts = path.split('.')
    for part in parts[:-1]:
        if part not in node or not isinstance(node[part], dict):
            raise ValueError('Missing parameter: ' + path)
        node = node[part]
    if parts[-1] not in node:
        raise ValueError('Missing parameter: ' + path)
    node[parts[-1]] = value


def recording_of(plan):
    """brief — без кадров и срезов; normal — срезы экономики; detailed — ещё и кадры мира."""
    recording = plan.get('recording')
    if recording is not None and recording not in ('brief', 'normal', 'detailed'):
        raise ValueError('Режим записи: brief, normal или detailed')
    if recording == 'detailed' and plan.get('profile'):
        raise ValueError('Профиль шагов не пишет полную историю мира')
    if recording is not None and 'recordWorld' in plan and bool(plan['recordWorld']) != (recording == 'detailed'):
        raise ValueError('recordWorld не совпадает с режимом записи')
    record_world = (recording == 'detailed') if recording is not None else bool(plan.get('recordWorld', True)) and not plan.get('profile', False)
    return record_world, recording in ('normal', 'detailed')


def single_changes(axes):
    """Первое значение каждой оси образует общий контроль. Остальные меняем по одному."""
    baseline = tuple(axis[0] for axis in axes)
    yield baseline
    for i, axis in enumerate(axes):
        for value in axis[1:]:
            yield baseline[:i] + (value,) + baseline[i+1:]


def expand(plan, workspace):
    if not isinstance(plan,dict):raise ValueError("Plan must be an object")
    fields(plan, ['version', 'id', 'scenario', 'economy', 'controllers', 'ticks', 'seeds',
                  'repetitions', 'mode', 'modelConfig', 'factors', 'composition', 'timeoutSeconds', 'profile', 'economyData', 'economyName', 'modelData', 'participants', 'recordWorld', 'ordinaryNpcCount', 'title', 'recording', 'science', 'ordinaryDifficulty', 'startingIndustry', 'electionPolicy', 'modelProvider', 'modelStudy', 'modelTiming', 'measurementTick', 'inspectionInterval', 'inspectionTicks', 'candidateTrace', 'decisionJournal', 'checkpointInterval', 'design', 'opening', 'generations', 'marketStyles', 'commerce', 'movementSpeedMultiplier', 'researchMode', 'cityTrial', 'cityStrategy','strategyPair'],
           ['version', 'id', 'scenario', 'economy', 'ticks', 'seeds', 'repetitions', 'mode', 'factors'] + ([] if 'ordinaryNpcCount' in plan else ['controllers']))
    if plan.get('researchMode','scientific') not in ('scientific','fast'):
        raise ValueError('Неизвестный режим исследования')
    if type(plan['version']) is not int or plan['version'] != 1 or not isinstance(plan['id'],str) or not re.fullmatch(r'[a-zA-Z0-9_-]{1,64}', str(plan['id'])):
        raise ValueError('Invalid plan version/id')
    if 'title' in plan and (not isinstance(plan['title'], str) or not plan['title'].strip() or len(plan['title']) > 80):
        raise ValueError('Название исследования: от 1 до 80 символов')
    if 'economyName' in plan and (not isinstance(plan['economyName'], str) or not 1 <= len(plan['economyName'].strip()) <= 120):
        raise ValueError('Название экономики должно содержать от 1 до 120 символов')
    ordinary = 'ordinaryNpcCount' in plan
    campaign_policy = {'ordinaryDifficulty', 'startingIndustry', 'electionPolicy'} & plan.keys()
    if campaign_policy and not ordinary:
        raise ValueError('Настройки обычной партии требуют обычную карту и состав')
    difficulty = plan.get('ordinaryDifficulty', 'Medium')
    industry = plan.get('startingIndustry')
    if difficulty not in ('Easy','Medium','Hard') or industry is not None and industry not in IDS:
        raise ValueError('Неизвестная сложность или стартовая отрасль')
    policy = plan.get('electionPolicy')
    if 'electionPolicy' in plan:
        validate_election_policy(policy)
        if plan.get('profile'): raise ValueError('Профилировщик шагов не принимает политику выборов')
    tick_limit = ORDINARY_TICKS if ordinary else 10_000
    if not integer(plan['ticks'], 1, tick_limit) or not integer(plan['repetitions'], 1, 500):
        raise ValueError('Обычная партия: тики 1..1000000, повторы 1..500' if ordinary else 'Use ticks1..10000, repetitions1..500')
    seeds = plan['seeds']
    if not isinstance(seeds, list) or not seeds or len(seeds) != len(set(seeds)) or any(not integer(s, 0, 2**64-1) for s in seeds):
        raise ValueError('Use distinct uint64 seeds')
    if plan['mode'] not in ('algorithmic', 'hybrid') or (plan['mode'] == 'hybrid') != ('modelConfig' in plan or 'modelData' in plan) or ('modelConfig' in plan and 'modelData' in plan):
        raise ValueError('Hybrid requires explicit real modelConfig; algorithmic forbids it')
    from research_strategy import validate_strategy
    strategic = validate_strategy(plan)
    advisory = plan.get('modelTiming') == 'advisory'
    if 'modelTiming' in plan and (not advisory or not ordinary or plan['mode'] != 'hybrid' or 'modelStudy' in plan):
        raise ValueError('Асинхронный консультант требует обычную гибридную партию без синхронного протокола')
    if 'modelProvider' in plan or 'modelStudy' in plan or advisory:
        if (plan['mode'] != 'hybrid' or plan.get('modelProvider') not in ('ollama', 'openai') or
                not strategic and not advisory and plan.get('modelStudy') not in ('stop', 'continue')):
            raise ValueError('Model study requires hybrid mode, an explicit provider and stop/continue fallback')
    if type(plan.get('profile',False)) is not bool or plan.get('profile',False) and plan['mode']!='algorithmic':
        raise ValueError('Step profiling requires an algorithmic run')
    if plan.get('timeoutSeconds') is not None and not integer(plan['timeoutSeconds'], 1, MAX_TIMEOUT):
        raise ValueError('Лимит времени: 1..14400 секунд')
    record_world, _ = recording_of(plan)
    if 'checkpointInterval' in plan and (not integer(plan['checkpointInterval'], 1, plan['ticks']) or
            record_world or plan.get('profile') or plan.get('modelStudy') == 'stop' or 'science' in plan):
        raise ValueError('Интервал восстановления требует обычной записи без кадров и непрерывного научного протокола')
    if plan.get('decisionJournal','strategic') not in ('off','strategic','extended'):
        raise ValueError('Неизвестный режим дневника решений')
    if 'candidateTrace' in plan:
        trace=plan['candidateTrace']
        fields(trace,['actor','from','to'],['from','to'])
        if (plan.get('profile') or not integer(trace['from'],0,plan['ticks']) or
                not integer(trace['to'],trace['from'],plan['ticks']) or
                'actor' in trace and not integer(trace['actor'],1,plan.get('ordinaryNpcCount',15)+1)):
            raise ValueError('Укажите участника и границы записи решений в пределах прогона')
    if 'measurementTick' in plan and (not integer(plan['measurementTick'], 0, plan['ticks']) or plan.get('profile')):
        raise ValueError('Measurement tick must be within the declared horizon of an unprofiled run')
    interval, inspection = plan.get('inspectionInterval'), plan.get('inspectionTicks', [])
    if (interval is not None and not integer(interval, 1, plan['ticks']) or not isinstance(inspection, list) or
        len(inspection) > 64 or not all(integer(tick, 0, plan['ticks']) for tick in inspection) or
        len(inspection) != len(set(inspection)) or len(inspection) + (plan['ticks']//interval if interval else 0) > 64 or
        plan.get('profile') and (inspection or interval)):
        raise ValueError('Точки 3D-просмотра должны лежать в пределах прогона. До 64 промежуточных точек.')
    if not isinstance(plan['factors'], list) or len(plan['factors']) > 6:
        raise ValueError('At most 6 factors')
    axes_named = {factor.get('path') for factor in plan['factors'] if isinstance(factor, dict)}
    if 'world.rebalance' in axes_named and (not ordinary or difficulty != 'Medium' or plan['economy'] != CLASSIC_ECONOMY or
            'npc.difficulty' in axes_named or plan['mode'] != 'algorithmic'):
        raise ValueError('Пилот баланса требует алгоритмический Medium на исходном I6-C8D')
    if 'model.selection' in axes_named:
        if (not ordinary or difficulty != 'Medium' or plan['economy'] != CLASSIC_ECONOMY or plan['mode'] != 'hybrid' or
                not plan.get('modelStudy') or plan['ticks'] >= 600 or len(plan['factors']) != 1 or
                plan['factors'][0].get('values') != ['ranked-control','llm'] or 'checkpointInterval' in plan):
            raise ValueError('Парное сравнение выбора требует два плеча Medium / I6-C8D, модель, общий горизонт до t600 и непрерывный протокол')
    if 'science' in plan:
        from research_experiment import validate_science
        validate_science(plan)
    growing = ordinary and plan['economy'] in ('real-economy-v1-18','real-economy-v1-19','real-economy-v1-20', *STRATEGY_ECONOMIES) and 'economyData' not in plan
    # Проверить явно указанный состав до запуска генератора профилей.
    if (isinstance(plan.get('generations'),dict) and any(g in STRATEGY_GENERATIONS for g in plan['generations'].values())
            and plan['economy'] not in STRATEGY_ECONOMIES):
        raise ValueError('Для V18–V20 выберите экономику 1.21, 1.22 или 1.23')
    if (isinstance(plan.get('generations'),dict) and 'V17' in plan['generations'].values()
            and plan['economy']!='real-economy-v1-20'):
        raise ValueError('Для V17 выберите экономику 1.20')
    if (isinstance(plan.get('generations'),dict) and 'V16' in plan['generations'].values()
            and plan['economy']!='real-economy-v1-19'):
        raise ValueError('Для V16 выберите экономику 1.19')
    if 'cityTrial' in plan:
        switches = plan['cityTrial']
        if (not growing or not isinstance(switches,dict) or
                switches.keys() - {'migration','extraShelf','flexibleRotation','startingCart'} or
                any(type(v) is not bool for v in switches.values())):
            raise ValueError('Переключатели города требуют 1.18–1.23 и логические значения')
    if ordinary and (not integer(plan['ordinaryNpcCount'],2 if growing else 3,10) or
            (plan['mode']=='hybrid' and not strategic and not advisory and 'modelStudy' not in plan) or
            any(k in plan for k in ('controllers','participants','composition'))):
        raise ValueError('Ordinary setup requires 3..10 NPC without roster overrides; hybrid requires a timing policy')
    if not ordinary and any(f.get('path')=='npc.productionPolicy' for f in plan['factors']):
        raise ValueError('Политика производства требует обычную карту и состав')
    if ordinary and any(f.get('path')=='npc.negotiationsEnabled' for f in plan['factors']):
        raise ValueError('Negotiation override is not an OrdinaryGameOptions setting')
    designed = 'design' in plan
    if designed and (not ordinary or plan['economy'] not in ORDINARY_PROFILES or 'science' in plan):
        raise ValueError('Конструктор требует обычную партию или поддерживаемый исследовательский профиль')
    if designed:
        if not isinstance(plan['design'], dict) or type(plan['design'].get('oneAtATime', False)) is not bool:
            raise ValueError('Проверьте режим сравнения конструктора')
        axes = []
        for factor in plan['factors']:
            fields(factor, ['path', 'values'], ['path', 'values'])
            axis, path = factor['values'], factor['path']
            if (not isinstance(path, str) or not (path.startswith(('actor.', 'world.')) or path in ('profile', 'ordinary.npcCount', 'map.mainRoadSurface', 'npc.generation'))
                    or not isinstance(axis, list) or not 1 <= len(axis) <= 32 or
                    any(type(v) not in (int, str, bool) for v in axis) or len(set(axis)) != len(axis)):
                raise ValueError('Для каждого фактора нужны 1–32 различных значения')
            axes.append(axis)
        design_rows = list(itertools.islice(single_changes(axes) if plan['design'].get('oneAtATime')
                                            else itertools.product(*axes), 65))
        if len(design_rows) > 64:
            raise ValueError('Допустимо до 64 комбинаций конструктора')
    else:
        axes = [values(f) for f in plan['factors']]
    paths = [f['path'] for f in plan['factors']]
    if len(paths) != len(set(paths)):
        raise ValueError('Conflicting duplicate factors')
    count = len(seeds) * plan['repetitions']
    if designed:
        count *= len(design_rows)
    else:
        for axis in axes:
            count *= len(axis)
    if count > 10000:
        raise ValueError('At most 10000 cells per series')
    scenario = read(source(plan['scenario'], workspace))
    economy = copy.deepcopy(plan['economyData']) if 'economyData' in plan else read(economy_source(plan, workspace))
    controllers = dict(version=1,humanActorId=1,finalTick=plan['ticks'],npcs=[]) if ordinary else read(source(plan['controllers'], workspace))
    model = copy.deepcopy(plan['modelData']) if 'modelData' in plan else read(source(plan['modelConfig'], workspace)) if 'modelConfig' in plan else None
    if advisory and isinstance(model, dict):
        model['timingPolicy'] = 'async-advisory-v1'
    if not isinstance(economy,dict) or type(plan.get('recordWorld',True)) is not bool:raise ValueError('Invalid economy/recording options')
    from research_workspace import prepare_participants
    setup=prepare_participants(plan,scenario,controllers,economy)
    # Обычная партия сама ставит горизонт 1000000. maxTicks профиля — исторический предел старых опытов.
    if not ordinary and plan['ticks'] > economy['world']['maxTicks']:
        raise ValueError('Ticks exceed profile maximum')
    if 'composition' in plan:
        composition = plan['composition']
        if not isinstance(composition, list) or not composition:
            raise ValueError('Composition must enumerate every NPC')
        for n in composition:
            fields(n, ['actorId', 'preferredInput'], ['actorId', 'preferredInput'])
        if sorted(n['actorId'] for n in composition) != sorted(n['actorId'] for n in controllers['npcs']):
            raise ValueError('Composition must enumerate every NPC exactly once')
        for n in controllers['npcs']:
            n['preferredInput'] = next(c['preferredInput'] for c in composition if c['actorId'] == n['actorId'])
    arms = []
    for index, combination in enumerate(design_rows if designed else itertools.product(*axes)):
        e, c = copy.deepcopy(economy), copy.deepcopy(controllers)
        c['finalTick'] = plan['ticks']
        ordinary_difficulty=difficulty
        ordinary_count=plan['ordinaryNpcCount'] if ordinary else None
        production_policy='control'
        arm_map = None
        if designed:
            from research_design import apply_design
            selected = dict(zip(paths, combination))
            if 'ordinary.npcCount' in selected:
                ordinary_count = selected['ordinary.npcCount']
                if not integer(ordinary_count, 2 if growing else 3, plan['ordinaryNpcCount']):
                    raise ValueError('Число NPC должно быть от 3 до размера списка участников')
            if 'profile' in selected:
                if selected['profile'] not in ORDINARY_PROFILES:
                    raise ValueError('Неизвестный профиль')
                e = read(economy_source(plan | {'economy': selected['profile']}, workspace))
            if 'map.mainRoadSurface' in selected:
                surface = selected['map.mainRoadSurface']
                if not scenario.get('layout', {}).get('mainRoadCells') or surface not in ('Dirt', 'OldRoad', 'Improved', 'Highway'):
                    raise ValueError('Для сравнения покрытия выберите карту с выделенной магистралью и поддерживаемый тип дороги')
                arm_map = scenario | dict(layout=scenario['layout'] | dict(mainRoadSurface=surface))
            apply_design(plan, selected, e, c, model)
        for path, value in zip(paths, combination) if not designed else ():
            if path=='ordinary.npcCount':
                if not ordinary or not integer(value,3,10):
                    raise ValueError('Количество NPC задаётся только для обычной партии и только в диапазоне 3..10')
                ordinary_count=value
            elif ordinary and path=='npc.difficulty':
                ordinary_difficulty=value
            elif path=='npc.productionPolicy':
                production_policy=value
            elif path=='world.rebalance':
                if value != 'control':
                    e = read(economy_source(plan | {'economy':'ordinary-e2-'+value}, workspace))
            elif path in ('model.selection','npc.generation'):
                continue
            elif path=='npc.baseWageMinor':
                scalar(e, path, value)
                maximum=e.get('npc',{}).get('maximumWageMinor')
                if not integer(value,1,10000) or not isinstance(maximum,int) or value>maximum:
                    raise ValueError('Целевая ставка NPC должна быть от 1 до maximumWageMinor и не выше 10000 сотых монеты')
            elif path in ('npc.difficulty', 'npc.negotiationsEnabled'):
                for n in c['npcs']:
                    n[path.split('.')[1]] = value
                    if path == 'npc.difficulty' and value != 'Hard':
                        n.pop('planning', None)
            else:
                scalar(e, path, value)
        if 'npc' in e and isinstance(e['npc'].get('baseWageMinor'),int) and isinstance(e['npc'].get('maximumWageMinor'),int) and e['npc']['baseWageMinor']>e['npc']['maximumWageMinor']:
            raise ValueError('Целевая ставка NPC выше записанного в профиле предела')
        if 'generations' in plan or 'npc.generation' in paths:
            if not ordinary:
                raise ValueError('Выбор поколения требует обычной партии')
            first = 1 if policy and policy['human']=='algorithmic' else 2
            roster = {str(i) for i in range(first, plan['ordinaryNpcCount']+2)}
            versions = plan.get('generations', {})
            bound = set() if strategic else set((model or {}).get('hybridActors') or range(2, ordinary_count+2)) if plan['mode']=='hybrid' else set()
            if (not isinstance(versions,dict) or not versions.keys() <= roster or
                    any(v not in GENERATIONS for v in versions.values()) or versions and 'npc.generation' in paths):
                raise ValueError('Проверьте поколения и номера алгоритмических участников')
            if 'npc.generation' in paths:
                value = combination[paths.index('npc.generation')]
                if value not in GENERATIONS or bound:
                    raise ValueError('Для парного сравнения V1 и V2 отключите гибридное управление')
                versions = {str(i):value for i in range(first, ordinary_count+2)}
            incompatible = bound | {a['actorId'] for a in c.get('researchActors', [])
                                    if a['template'] in ('reference-v1','Medium+LLM','Strategic E3') or
                                    a.get('settings',{}).get('productionPolicy')}
            if any(versions.get(str(i), CLASSIC) != CLASSIC for i in incompatible):
                raise ValueError('Гибрид, эталонная стратегия и политики производства V1 несовместимы с V2')
            if not c.get('npcs'):
                c['npcs'] = read(ROOT/'scenarios/baseline-controllers.json')['npcs']
            c['generations'] = {k:v for k,v in versions.items() if int(k)<=ordinary_count+1}
        if 'marketStyles' in plan:
            styles = plan['marketStyles']
            if (not isinstance(styles, dict) or 'generations' not in plan or
                    any(plan['generations'].get(k) not in ('V5','V6','V7','V8','V9','V9E','V10','V11','V12','V13','V14','V15','V15.1','V16','V17',*STRATEGY_GENERATIONS) or v not in MARKET_STYLES for k,v in styles.items())):
                raise ValueError('Укажите торговый стиль только для участников V5–V20')
            c['marketStyles'] = {k:v for k,v in styles.items() if k in c['generations']}
        options = dict(npcCount=ordinary_count,difficulty=ordinary_difficulty) if ordinary else None
        if growing:
            if ordinary_count == 2:
                options['researchPopulation'] = 200
            if 'cityTrial' in plan:
                options['cityTrial'] = plan['cityTrial']
        if any(g in STRATEGY_GENERATIONS for g in (c.get('generations') or {}).values()) and e.get('id') not in STRATEGY_ECONOMIES:
            raise ValueError('Для V18–V20 выберите экономику 1.21, 1.22 или 1.23')
        if 'V17' in (c.get('generations') or {}).values() and e.get('id')!='real-economy-v1-20':
            raise ValueError('Для V17 выберите экономику 1.20')
        if 'V16' in (c.get('generations') or {}).values() and e.get('id')!='real-economy-v1-19':
            raise ValueError('Для V16 выберите экономику 1.19')
        if {'V15','V15.1'}.intersection((c.get('generations') or {}).values()) and not growing:
            raise ValueError('Для V15 и V15.1 выберите экономику 1.18–1.23')
        if 'cityStrategy' in plan:
            if plan['cityStrategy'] not in ('E','F','G','H') or 'V14' not in (c.get('generations') or {}).values():
                raise ValueError('Вариант E/F/G/H требует контроллера V14')
            c['cityStrategy'] = plan['cityStrategy']
        custom_city=(e.get('id')=='vnext-lab-custom-1' and
                     ((e.get('world',{}).get('rules') or {}).get('industry') or {}).get('city') is not None)
        if 'movementSpeedMultiplier' in plan:
            speed=plan['movementSpeedMultiplier']
            if (options is None or not (custom_city or e.get('id','').startswith('real-economy-')) or
                    type(speed) not in (int,float) or speed not in (0.90,0.95,1,1.05,1.10,1.15,1.20)):
                raise ValueError('Коэффициент движения для реалистичной экономики от 0,90 до 1,20 с шагом 0,05')
            options['movementSpeedMultiplier']=speed
        controls=plan.get('commerce',{})
        if not isinstance(controls,dict) or not set(controls)<={'direct','preorders','forecast','limitSurplus','specialize','announcedRetail','pickupPolicy'} or any(
                type(controls[key])!=bool for key in ('direct','preorders','limitSurplus','specialize','announcedRetail') if key in controls):
            raise ValueError('Проверьте параметры переговоров')
        forecast=controls.get('forecast',{})
        if (not isinstance(forecast,dict) or not set(forecast)<={'horizonPeriods','confidencePercent','capAtBase'} or
                type(forecast.get('capAtBase',False))!=bool or any(
                    type(forecast.get(k,1))!=int or not 1<=forecast.get(k,1)<=n for k,n in
                    (('horizonPeriods',8),('confidencePercent',95)))):
            raise ValueError('Проверьте параметры прогноза V9')
        supply = e.get('world', {}).get('rules', {}).get('industry', {}) or {}
        living=(supply.get('supply') or {}).get('living')
        if {'V11','V12','V13','V14','V15','V15.1','V16','V17',*STRATEGY_GENERATIONS}.intersection((c.get('generations') or {}).values()) and not living:
            raise ValueError('Для V11–V14 выберите экономику 1.16–1.23')
        if {'V9E','V10','V11','V12','V13','V14','V15','V15.1','V16','V17',*STRATEGY_GENERATIONS}.intersection((c.get('generations') or {}).values()) and not supply.get('supply'):
            raise ValueError('Для V9E и V10 выберите 1.15 со снабжением')
        if {'V6','V7','V8','V9','V9E','V10','V11','V12','V13','V14','V15','V15.1','V16','V17',*STRATEGY_GENERATIONS}.intersection((c.get('generations') or {}).values()):
            if options is None or not custom_city and e.get('id') not in ('real-economy-v1-10','real-economy-v1-11','real-economy-v1-12','real-economy-v1-13','real-economy-v1-14','real-economy-v1-15','real-economy-v1-15-trade','real-economy-v1-15-supply','real-economy-v1-16','real-economy-v1-17','real-economy-v1-18','real-economy-v1-19','real-economy-v1-20', *STRATEGY_ECONOMIES):
                raise ValueError('Для V6–V14 выберите совместимую экономику 1.10–1.23')
            options['commerceVersion']=1
            if 'pickupPolicy' in controls and (controls['pickupPolicy']!='bid-v1' or
                    len(c['generations'])!=ordinary_count+2-first or
                    any(g not in STRATEGY_GENERATIONS for g in c['generations'].values()) or not controls.get('direct',True) or not controls.get('preorders',True)):
                raise ValueError('Для переговоров о самовывозе нужны V18, V19 или V20, прямые сделки и предварительные заказы')
            c['commerce']=dict(direct=controls.get('direct',True),preorders=controls.get('preorders',True))
            if 'pickupPolicy' in controls:
                c['commerce']['pickupPolicy']=controls['pickupPolicy']
            for key in ('specialize','announcedRetail'):
                if controls.get(key) and set(c['generations'].values()).intersection({'V12','V13','V14','V15','V15.1','V16','V17',*STRATEGY_GENERATIONS}):
                    c['commerce'][key]=True
            if controls.get('limitSurplus') and set(c['generations'].values()).intersection({'V12','V13','V14','V15','V15.1','V16','V17',*STRATEGY_GENERATIONS}):
                c['commerce']['limitSurplus']=True
            if forecast and {'V9','V9E','V10','V11','V12','V13','V14','V15','V15.1','V16','V17',*STRATEGY_GENERATIONS}.intersection(c['generations'].values()):
                c['commerce']['forecast']=forecast
        opening = e.get('world', {}).get('rules', {}).get('startingSpecializations') or {}
        industrial = opening.get('industrialOpening') is True
        allowed = IDS if industrial else LEGACY
        if industry and industry not in allowed:
            raise ValueError('Эта отрасль недоступна в выбранной экономике')
        if options is not None and opening.get('opening'):
            start = plan.get('opening', {})
            fields(start, ['mode', 'maximumPercent', 'bonus', 'pinFirst', 'frozen', 'industries', 'productionTrial', 'livingTrial', 'industrialTrial', 'preparedSupply', 'experimentalFullStart', 'advancedBuildingPriceMinor'], [])
            if 'industrialTrial' in start and (start['industrialTrial'] not in ('F','P1','P2','P3','H') or
                    plan.get('economy')!='real-economy-v1-17' or 'economyData' in plan or 'livingTrial' in start):
                raise ValueError('Вариант промышленного развития требует исходный профиль 1.17')
            if 'livingTrial' in start:
                trial=start['livingTrial']
                choices={'B':dict(delegatePurchases=False,delegateFleet=False,invest=False),
                         'K':dict(delegateFleet=False,invest=False),
                         'C':dict(invest=False),'D':{},'E':dict(sharedMarket=True),
                         'F':dict(sharedMarket=True,importPercent=68),'G':dict(sharedMarket=True,importPercent=45),
                         'S':dict(sharedMarket=True,importPercent=30),
                         'R':dict(sharedMarket=True,regionalMinor=175),
                         'T':dict(sharedMarket=True,components=True),
                         'N':dict(sharedMarket=True,regionalMinor=175,components=True,invest=False),
                         'H':dict(sharedMarket=True,regionalMinor=175,components=True)}
                if not living or not isinstance(trial,str) or trial not in choices:
                    raise ValueError('Режим Живой экономики требует профиль 1.16')
                living.update(dict(delegatePurchases=True,delegateFleet=True,invest=True,sharedMarket=False,
                                   importPercent=100,regionalMinor=0,components=False))
                living.update(choices[trial])
            if 'productionTrial' in start:
                trial=start['productionTrial']
                choices={'T150-neutral':(150,6667),'T150-balanced':(150,8000),'T150-full':(150,10000),
                         'T170-neutral':(170,5882),'T170-balanced':(170,7000),'T170-full':(170,10000)}
                if not supply.get('supply') or not isinstance(trial,str) or trial not in choices:
                    raise ValueError('Выберите режим производства для экономики 1.15 со снабжением')
                t,w=choices[trial]
                options['productionTrial']=dict(durationPercent=t,wageBasisPoints=w)
            if type(start.get('preparedSupply',False)) is not bool:
                raise ValueError('Неверный тип старта')
            if start.get('preparedSupply'):
                if not supply.get('supply') or ordinary_count!=9:
                    raise ValueError('Подготовленный город требует 1.15 со снабжением и десять участников')
                options['preparedSupply']=True
            if opening.get('basicSupport'):
                full = start.get('experimentalFullStart',False)
                if type(full) is not bool:
                    raise ValueError('Неверный режим столичной поддержки')
                if full and (e.get('world',{}).get('rules',{}).get('industry',{}).get('city') or {}).get('policy') is not None:
                    raise ValueError(f"{e['id']} поддерживает шесть базовых отраслей на старте")
                if full:
                    options['experimentalFullStart'] = True
                else:
                    allowed = BASIC
                if 'advancedBuildingPriceMinor' in start:
                    price = start['advancedBuildingPriceMinor']
                    if not integer(price,100,1000000):
                        raise ValueError('Проверьте цену развитого предприятия')
                    options['advancedBuildingPriceMinor'] = price
            elif {'experimentalFullStart','advancedBuildingPriceMinor'} & start.keys():
                raise ValueError('Нужна экономика 1.10')
            if 'industries' in start:
                chosen = start['industries']
                if (not industrial or not isinstance(chosen, list) or not chosen or
                        any(i not in allowed for i in chosen) or len(set(chosen)) != len(chosen)):
                    raise ValueError('Выберите доступные стартовые отрасли без повторов в текущем режиме')
                allowed = [i for i in IDS if i in chosen]
                options['availableIndustries'] = allowed
            mode, cap = start.get('mode', 'economic'), start.get('maximumPercent', 120)
            if (mode not in ('economic', 'balanced', 'random', 'manual') or not integer(cap,100,120)
                    or any(type(start[k]) is not bool for k in ('bonus','pinFirst') if k in start)):
                raise ValueError('Проверьте режим и предел поддержки от 100 до 120%')
            options.update(specializationMode=mode, maximumSupportPercent=cap if start.get('bonus',True) else 100)
            frozen = start.get('frozen', [])
            if (not isinstance(frozen, list) or frozen and len(frozen) != ordinary_count+1 or
                    any(v not in allowed for v in frozen)):
                raise ValueError('Состав изменился. Снимите фиксацию или обновите назначения.')
            pins = dict(enumerate(frozen,1))
            if industry and (start.get('pinFirst') or mode == 'manual' and not frozen):
                pins[1] = industry
            for actor in (c or {}).get('researchActors', []):
                if actor.get('industry'):
                    if industrial and frozen and pins[actor['actorId']] != actor['industry']:
                        raise ValueError('Индивидуальная отрасль отличается от закреплённого состава')
                    pins[actor['actorId']] = actor['industry']
            if any(row not in allowed for row in pins.values()):
                raise ValueError('Назначенная отрасль отключена или несовместима с профилем')
            if mode == 'manual' and len(pins) != ordinary_count+1:
                raise ValueError('Укажите отрасли каждого участника или зафиксируйте состав')
            if pins:
                options['specializationRoster'] = [dict(actorId=k,industryId=v) for k,v in sorted(pins.items())]
        elif 'opening' in plan:
            raise ValueError('Выбор специализаций требует профиль 1.4')
        elif options is not None and industry is not None:
            options['startingIndustry'] = industry
        if options is not None and production_policy != 'control':
            options['npcProductionPolicy'] = production_policy
        if policy and type(policy['ballot']) is int and policy['ballot'] > ordinary_count + 1:
            raise ValueError('Кандидат должен быть в составе каждого сравниваемого мира')
        arms.append(dict(id=f'arm-{index}', factors=dict(zip(paths, combination)), economy=e, controllers=c, setup=setup,ordinary=options,electionPolicy=policy))
        if arm_map is not None:
            arms[-1]['scenario'] = arm_map
    if plan.get('strategyPair'):
        if len(arms)!=1:
            raise ValueError('Укажите один мир для сравнения с алгоритмом')
        arms[0].update(factors={'v18.management':'model'})
        arms.insert(0,dict(arms[0],id='control-v18',mode='algorithmic',factors={'v18.management':'control'}))
    return scenario, model, arms


def refresh_projection(path):
    """Подтверждает хеш уже существующего vNext-профиля после правки поддержанного поля."""
    dll = ROOT/'src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'
    if not dll.is_file():
        raise ValueError('Нет сборки Research.Runner. Откройте ResearchLab.cmd, чтобы подготовить лабораторию, и повторите исследование.')
    temporary = Path(str(path)+'.hash.tmp')
    completed = subprocess.run(['dotnet', str(dll), '--refresh-projection-hash', str(path), str(temporary)], timeout=60, check=False, capture_output=True, text=True)
    if completed.returncode != 0 or not temporary.is_file():
        temporary.unlink(missing_ok=True)
        detail=(completed.stderr or completed.stdout or str(completed.returncode)).strip()
        raise ValueError('Не удалось подтвердить хеш профиля: '+detail[-500:])
    os.replace(temporary, path)


def runner_protocol(plan, arm=None):
    study = plan.get('modelStudy')
    options = dict(researchMode=plan.get('researchMode','scientific'), modelWait=bool(study) or not plan.get('profile', False) and 'ordinaryNpcCount' not in plan)
    if not plan.get('profile'):
        options['decisionJournal'] = plan.get('decisionJournal','strategic')
    if 'measurementTick' in plan:
        options['measurementTick'] = plan['measurementTick']
    if (arm or {}).get('mode')=='algorithmic' and plan.get('strategyPair'):
        plan={k:v for k,v in plan.items() if k not in ('modelData','modelProvider')}
    if (plan.get('modelData') or {}).get('strategy'):
        options['strategy']=plan['modelData']['strategy']['timing']
    if 'modelProvider' in plan:
        options['modelProvider'] = plan['modelProvider']
    if study:
        options['modelStudy'] = study
    for key in ('inspectionInterval', 'inspectionTicks', 'candidateTrace'):
        if key in plan:
            options[key] = plan[key]
    # Старые задания и их возобновления сохраняют выбранный при создании формат.
    if plan['ticks'] >= 3000 and plan.get('recording') in ('normal','brief') and not plan.get('profile'):
        options['indexedHistory'] = True
    if 'checkpointInterval' in plan:
        options['checkpointInterval'] = plan['checkpointInterval']
    elif plan['ticks'] >= 3000 and not recording_of(plan)[0] and not plan.get('profile') and study != 'stop' and 'science' not in plan:
        options['checkpointInterval'] = 1000
    return options


def command(folder, job, output):
    if 'hiring' in job:
        from research_hiring import command as hiring_command
        return hiring_command(folder, job, output)
    path = folder / 'inputs' / job['arm']
    mode = job['mode']
    scenario = path/'scenario.json' if 'map.mainRoadSurface' in job.get('factors', {}) else folder/'inputs/scenario.json'
    cmd = runner_command(str(output), 'baseline' if mode == 'algorithmic' else 'hybrid', 'headless',
                         job['ticks'], job['seed'], str(scenario),
                         str(path/'controllers.json'), job.get('modelProvider', 'ollama'), str(folder/'inputs/model.json'))
    # Reuse the common runner CLI, without rebuilding per cell.
    cmd = ['dotnet', str(ROOT/'src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'), *cmd[cmd.index('--')+1:]]
    if (path/'ordinary.json').is_file():
        # The C# resolver owns actor slots, capacities and modern policy settings.
        options=read(path/'ordinary.json')|dict(seed=job['seed'])
        startup=output.with_name(output.name+'-new-game.json');write(startup,options)
        cmd=cmd[:2]+[v for flag,value in zip(cmd[2::2],cmd[3::2]) if flag not in ('--controllers','--seed') for v in (flag,value)]
        cmd+=['--new-game',str(startup)]
        if (path/'controllers.json').is_file() and {'researchActors','generations'} & read(path/'controllers.json').keys():
            cmd+=['--controllers', str(path/'controllers.json')]
    cmd += ['--research-mode',job.get('researchMode','scientific')]
    if not job.get('profile'):cmd+=['--progress','true']
    if job.get('profile'):
        cmd += ['--profile','true']
    else:
        cmd += ['--inspection-checkpoints', 'true']
        if job.get('inspectionInterval'):
            cmd += ['--inspection-interval', str(job['inspectionInterval'])]
        if job.get('inspectionTicks'):
            cmd += ['--inspection-ticks', ','.join(map(str, job['inspectionTicks']))]
    if job.get('recordWorld',False):cmd += ['--research','true']
    if job.get('economySample'):cmd += ['--economy-sample','true']
    if job.get('recording') in ('normal', 'detailed') and not job.get('profile'):
        cmd += ['--economy-diagnostics', 'true']
    if 'decisionJournal' in job:
        cmd += ['--decision-journal',job['decisionJournal']]
    if 'candidateTrace' in job:
        trace=job['candidateTrace']
        cmd += ['--candidate-trace','true','--trace-from',str(trace['from']),'--trace-to',str(trace['to'])]
        if 'actor' in trace:cmd += ['--trace-actor',str(trace['actor'])]
    if job.get('modelWait',False):cmd += ['--model-wait','true']
    if job.get('modelStudy'):cmd += ['--model-study', job['modelStudy']]
    if selector := job.get('factors', {}).get('model.selection'):
        cmd += ['--matched-choice','true']
        if selector == 'ranked-control':
            cmd += ['--ranked-choice','true']
    if 'measurementTick' in job:cmd += ['--measurement-tick', str(job['measurementTick'])]
    if (path/'setup.json').exists():cmd += ['--research-setup',str(path/'setup.json')]
    if (path/'electionPolicy.json').is_file():
        policy = read(path/'electionPolicy.json')
        cmd += ['--research-human', policy['human'], '--research-ballot', str(policy['ballot']),
                '--research-continue-after-victory', str(policy['continueAfterVictory']).lower()]
    else:
        cmd += ['--human-ballot', 'self']
    if not job.get('recordWorld') and not job.get('profile'):
        cmd += ['--compress-controller-turns', 'true']
        if job.get('indexedHistory'):
            cmd += ['--indexed-history','true']
    if job.get('checkpointInterval') or (path/'electionPolicy.json').is_file() and not job.get('recordWorld'):
        cmd += ['--checkpoint', str(checkpoint_path(output)), '--checkpoint-on-cancel', 'true']
        if job.get('checkpointInterval'):
            cmd += ['--checkpoint-interval', str(job['checkpointInterval'])]
    if job.get('resumeAttempt'):
        previous = output.with_name(str(job['resumeAttempt']))
        new_run_flags = {'--scenario','--new-game','--controllers','--seed','--research-setup'}
        cmd = cmd[:2]+[v for flag,value in zip(cmd[2::2],cmd[3::2]) if flag not in new_run_flags for v in (flag,value)]
        cmd += ['--recovery-seed', str(job['seed'])]
        progress = previous/'run-progress.json'
        if progress.is_file() and not progress.is_symlink():
            saved_identity = read(progress).get('configHash')
            if saved_identity:
                cmd += ['--recovery-config', saved_identity]
        return [*cmd, '--load', str(checkpoint_path(previous)), '--recover-backup', 'true']
    return [*cmd, '--economy', str(path/'economy.json')]


def checkpoint_path(attempt):
    return attempt.with_name(attempt.name+'-world.save.json')


def checkpoint_files(attempt):
    primary = checkpoint_path(attempt)
    return [path for path in (primary, primary.with_suffix('.json.bak')) if path.is_file() and not path.is_symlink()]


def verified_tick(attempt, progress, files):
    primary = checkpoint_path(attempt)
    if not progress.get('recoveryFile'):
        return progress.get('checkpointTick') if primary in files else None
    for path in files:
        proof = progress.get('recoveryFile' if path == primary else 'recoveryBackup')
        try:
            if not isinstance(proof,dict) or path.stat().st_size != proof.get('bytes') or path.stat().st_size > 64*1024*1024:
                continue
            digest=hashlib.sha256()
            with path.open('rb') as stream:
                for block in iter(lambda:stream.read(1024*1024),b''):
                    digest.update(block)
            if digest.hexdigest()==proof.get('sha256'):
                if proof.get('pageBytes'):
                    from research_checkpoint import pages
                    blocks = {file:len(data) for file,data,_ in pages(read(path),primary.with_name(primary.name+'.parts'))}
                    if sum(blocks.values()) != proof['pageBytes']:
                        continue
                return proof.get('tick')
        except (OSError,ValueError,KeyError,TypeError):
            pass
    return None


def permits_resume(series, job):
    return (not job.get('recordWorld') and not job.get('profile') and
            'science' not in series['plan'] and 'model.selection' not in job.get('factors', {}) and job.get('modelStudy') != 'stop' and
            (job.get('checkpointInterval') or 'electionPolicy' in series['plan']))


def attempt_diagnostic(out, job, kind, code, message, metadata=None, stderr=None):
    try:
        progress = read(out/'run-progress.json')
    except (OSError, ValueError):
        progress = {}
    failure = progress.get('failure') if kind == 'runner' else None
    if not failure and kind == 'runner' and stderr is not None:
        try:
            with stderr.open('rb') as stream:
                stream.seek(max(0, stderr.stat().st_size-4096))
                lines = stream.read().decode('utf-8', errors='replace').splitlines()
            last_error = next((line for line in reversed(lines) if re.match(r'^\w+(Exception|Error): ', line)), None)
            if last_error:
                error_type, message = last_error.split(': ', 1)
                code = error_type
        except OSError:
            pass
    usage = (metadata or {}).get('elapsed_seconds')
    checkpoints = checkpoint_files(out)
    return dict(version=1, **(failure or dict(kind=kind, code=code, message=message)),
                tick=progress.get('lastCompletedTick',progress.get('tick')), target=job['ticks'],
                activeSeconds=(metadata or {}).get('active_seconds', progress.get('activeSeconds')),
                cleanupSeconds=(metadata or {}).get('cleanup_seconds'), startTick=progress.get('startTick'),
                budget=(metadata or {}).get('budget'), forced=(metadata or {}).get('forced'),
                phase=progress.get('phase'), lastSuccessfulAction=progress.get('lastSuccessfulAction'),
                elapsedSeconds=usage if usage is not None else progress.get('elapsedSeconds'),
                heartbeatAt=progress.get('heartbeatAt'), lastAdvancedAt=progress.get('lastAdvancedAt'),
                peakWorkingSetBytes=progress.get('peakWorkingSetBytes'), modelQueue=progress.get('modelQueue'),
                checkpointTick=verified_tick(out,progress,checkpoints),
                checkpointFiles=[path.name for path in checkpoints],
                checkpointWarning=progress.get('checkpointWarning'), resumedFrom=job.get('resumeAttempt'))


def run_budget(plan, job, folder, series, *, interactive=False):
    if 'timeoutSeconds' in plan:
        if interactive:
            job['budgetSource'] = 'Лимит задан в плане' if plan['timeoutSeconds'] else 'Ограничение времени выключено'
        return plan['timeoutSeconds']
    keys = ('scenario', 'ordinaryNpcCount', 'recording', 'mode', 'modelStudy', 'modelProvider', 'modelTiming')
    model_input = folder/'inputs/model.json'
    model_digest = digest(model_input) if job['mode'] == 'hybrid' and model_input.is_file() else None
    def active(cell):
        check = cell.get('check', {})
        if interactive and check.get('active_seconds') is not None:
            return check['active_seconds']
        return check.get('elapsed_seconds')

    rates = [
        elapsed/cell['ticks'] for experiment in series
        if all(experiment['plan'].get(key) == plan.get(key) for key in keys)
        and (job['mode'] != 'hybrid' or
             experiment.get('inputs', {}).get('inputs/model.json') == model_digest)
        for cell in experiment['jobs'] if cell['status'] == 'succeeded' and not cell.get('resumeAttempt') and
        cell.get('factors', {}).get('model.selection') == job.get('factors', {}).get('model.selection') and
        (elapsed := cell.get('check', {}).get('elapsed_seconds')) and cell['ticks'] >= max(200, job['ticks']//4)
    ]
    # В интерактивной очереди учитываем достигнутую границу тайм-аута,
    # в том числе у повторно поставленного задания. Не смешиваем продолжения.
    partial = []
    if interactive:
        for experiment in series:
            if any(experiment['plan'].get(k) != plan.get(k) for k in (*keys, 'ordinaryDifficulty', 'startingIndustry', 'economy')):
                continue
            if job['mode'] == 'hybrid' and experiment.get('inputs', {}).get('inputs/model.json') != model_digest:
                continue
            for cell in experiment['jobs']:
                if cell.get('factors') != job.get('factors'):
                    continue
                for attempt in cell.get('diagnostics', {}).values():
                    if attempt.get('kind') != 'timeout' or attempt.get('resumedFrom') or attempt.get('startTick'):
                        continue
                    elapsed = attempt.get('activeSeconds') or attempt.get('elapsedSeconds')
                    tick = attempt.get('tick')
                    if elapsed and tick and tick >= 200:
                        partial.append(elapsed/tick)
        job['budgetSource'] = 'Начальная оценка 10 тик/с' + (' и резерв на модель' if model_digest and job.get('modelWait') else '')
    if rates or partial:
        from statistics import median
        success = median(rates[-10:]) if rates else 0
        slow = max(partial[-10:], default=0)
        estimate = 60 + job['ticks'] * max(success, slow) * 2
        if interactive:
            job['budgetSource'] = ('По скорости до тайм-аута' if slow > success else 'По завершённым прогонам') + ' · двойной запас и 60 с'
    else:
        estimate = 60 + job['ticks'] / 10
        if model_digest is not None and job.get('modelWait') and job.get('factors', {}).get('model.selection') != 'ranked-control':
            model = read(model_input)
            policy = model.get('policy') or {}
            timeout = (model.get('runtime') or {}).get('timeoutMilliseconds', 4000) / 1000
            requests = 1 + job['ticks'] // policy.get('budgetPeriodTicks', 120)
            actors = len(model.get('hybridActors') or []) or plan.get('ordinaryNpcCount', 3)
            estimate += timeout * (1 + requests * actors * policy.get('maximumRequestsPerPeriod', 4))
    return min(MAX_TIMEOUT, max(180, int(estimate + 1)))


def merge_samples(previous, output):
    # Это входные настройки того же мира. Не подменяем их настройками новой серии.
    settings=previous/'resolved-settings.json'
    if settings.is_file() and not settings.is_symlink() and not (output/settings.name).exists():
        shutil.copyfile(settings,output/settings.name)
    old = previous/'economy-samples.jsonl'
    current = output/'economy-samples.jsonl'
    if not old.is_file() or not current.is_file():
        return
    progress = read(output/'run-progress.json')
    start = progress['startTick']
    current_measurement = output/'measurement.json'
    after = read(current_measurement) if current_measurement.is_file() else {}
    point = None
    temporary = current.with_suffix('.tmp')
    with old.open(encoding='utf-8') as prefix, current.open(encoding='utf-8') as suffix, temporary.open('w', encoding='utf-8') as target:
        last_tick = -1
        for line in prefix:
            if not line.endswith('\n'):
                break  # Процесс мог остановиться во время записи последней строки.
            row = json.loads(line)
            tick = row['tick']
            if tick >= start:
                break
            if type(tick) is not int or tick <= last_tick:
                raise ValueError('Нарушена последовательность срезов экономики до точки восстановления')
            last_tick = tick
            if tick == after.get('requestedTick') and not row.get('votingPending'):
                point = row
            target.write(line)
        for line in suffix:
            if not line.endswith('\n'):
                break
            tick = json.loads(line)['tick']
            if type(tick) is not int or tick < start or tick <= last_tick:
                raise ValueError('Нарушена последовательность срезов экономики после восстановления')
            last_tick = tick
            if tick != start or tick in (0, 1, after.get('requestedTick'), progress['target']) or tick % 30 == 0:
                target.write(line)
    os.replace(temporary, current)
    if after and after.get('point') is None and point is not None:
        write(current_measurement, after | {'point': point})


def measure(folder):
    """Research-only outputs. Missing metrics stay null rather than invented zero."""
    from research_metrics import measure as measure_export
    result = measure_export(folder)
    if 'measurement' in result:
        from research_experiment import METRICS, extract_run
        point = extract_run(folder, list(METRICS), cached=result,
            measurement_tick=result['measurement']['requestedTick'])['metrics']
        result['comparisonMetrics'] = point | dict(capitalMinor=point['cityCapitalMinor'], cashMinor=point['participantCashMinor'], employment=point['employed'])
    return result


def previous_rates(path):
    # E4.1 хранит окна только в истории. Читаем с конца один раз на паузу.
    try:
        if path.is_symlink():
            return None
        with path.open('rb') as stream:
            offset = stream.seek(0, 2)
            suffix = b''
            while offset:
                size = min(offset, 65536)
                offset -= size
                stream.seek(offset)
                lines = (stream.read(size) + suffix).split(b'\n')
                suffix = lines.pop(0) if offset else b''
                for line in reversed(lines):
                    if not line:
                        continue
                    try:
                        row = json.loads(line)
                    except ValueError:
                        continue
                    if row.get('status') == 'paused':
                        continue
                    if row.get('ticksPerSecond30') is not None or row.get('ticksPerSecond60') is not None:
                        return {k: row.get(k) for k in ('tick', 'ticksPerSecond30', 'ticksPerSecond60')}
                    return None
    except OSError:
        pass
    return None


class Lab:
    def __init__(self, workspace, executor=run_checked, *, interactive=False):
        self.interactive = interactive
        self.last_pause = {}
        self.workspace = Path(workspace).resolve()
        self.workspace.mkdir(parents=True, exist_ok=True)
        self.executor = executor
        from research_lab_launch import git_dirty, git_head
        build = runner_build(self.workspace)
        self.commit = build['commit'] or git_head()
        self.commit_dirty = git_dirty()
        self.commit_verified = build['commit'] is not None
        os.environ['DELSK_COMMIT'] = build['commit'] or 'unverified'
        self.lock = threading.RLock()
        self.wake = threading.Condition(self.lock)
        self.publish_lock = threading.Lock()
        from research_executors import Pool
        self.pool=Pool()
        self.active = {}
        self.wait_reason = None
        self.hardware = resources.hardware()
        self.monitor = resources.Monitor(self.hardware)
        self.resource_path = self.workspace/'resources.local.json'
        self.policy = resources.validate({})
        from research_calibration import saved as profile
        self.calibrated = profile(self.workspace,self.hardware)
        self.tuning = None
        self.changes = []
        self.resource_error = None
        if self.resource_path.exists():
            try:
                saved = read(self.resource_path)
                if saved.get("machine") != self.hardware["machine"]:
                    raise ValueError('Компьютер изменился')
                self.policy = resources.validate(saved["policy"])
            except (OSError,ValueError,TypeError,KeyError,AttributeError) as error:
                self.resource_error = f'{error}. Локальная настройка не применена.'
        if not self.calibrated and (self.workspace/'calibration.local.json').exists():
            self.resource_error=self.resource_error or 'Профиль подбора устарел или относится к другой системе'
        self.thread = None
        self.stopping = False
        self.paused = True
        from research_workspace import Workspace
        self.views=Workspace(self)
        queue = self.workspace/'queue.json'
        save_queue = not queue.exists()
        self.series = [] if save_queue else read_metadata(queue)
        # An interrupted process is never silently considered successful or reissued.
        for s in self.series:
            for j in s['jobs']:
                if j['status'] == 'running':
                    save_queue = True
                    j.update(status='interrupted', error='Лаборатория остановилась. Возобновите с контрольной точки или запустите заново.')
                    attempt = self.workspace/s['id']/'runs'/j['id']/str(j['attempt'])
                    j.setdefault('diagnostics', {})[str(j['attempt'])] = attempt_diagnostic(
                        attempt, j, 'interrupted', 'LabInterrupted', j['error'])
        # Повторное открытие завершённых исследований оставляет очередь на диске нетронутой.
        if save_queue:
            self.save()

    def save(self):
        write(self.workspace/'queue.json', self.series)

    def snapshot(self):
        with self.lock:
            series=copy.deepcopy(self.series)
            for s in series:
                if 'createdSeconds' not in s:
                    try:
                        s['createdSeconds'] = int((self.workspace/s['id']/'plan.json').stat().st_mtime)
                    except OSError:
                        pass
                for j in s['jobs']:
                    attempt = self.workspace/s['id']/'runs'/j['id']/str(j['attempt'])
                    j['resumeAttempts'] = ([n for n in range(1, j['attempt']+1) if checkpoint_files(attempt.with_name(str(n)))]
                                           if j['status'] in ('interrupted','cancelled','timeout','failed') and permits_resume(s, j) else [])
                    if j['status']=='running':
                        file=self.workspace/s['id']/'runs'/j['id']/str(j['attempt'])/'run-progress.json'
                        if not file.exists():file=file.with_name('progress.json')
                        try:
                            j['progress'] = read(file)
                            p = j['progress']
                            p['speedHistory'] = resources.speed_history(attempt/'performance.jsonl')
                            if p.get('status') == 'paused' and 'beforePause' not in p:
                                key = (attempt, p.get('tick'))
                                if self.last_pause.get(attempt, (None,))[0] != key:
                                    self.last_pause[attempt] = (key, previous_rates(attempt/'performance.jsonl'))
                                p['beforePause'] = self.last_pause[attempt][1]
                            elif p.get('status') != 'paused':
                                self.last_pause.pop(attempt,None)
                            budget_file = attempt/'run-budget.json'
                            if budget_file.is_file() and not budget_file.is_symlink():
                                p['budget'] = read(budget_file)
                        except (OSError,ValueError):pass
            return dict(paused=self.paused, running=self.thread is not None and self.thread.is_alive(),
                        workspace=str(self.workspace), series=series, resources=self.resource_status())

    def resource_status(self):
        return dict(executors=self.pool.snapshot(),hardware=self.hardware|resources.memory()|self.monitor.sample(), policy=self.policy,
                    limits=resources.limits(self.hardware,self.policy,self.calibrated),
                    active=[{k:v for k,v in a.items() if k!="token"} for a in self.active.values()],waiting=self.wait_reason,error=self.resource_error,
                    changes=self.changes[-16:],tuning=self.tuning,calibration=self.calibrated)

    def configure(self, raw):
        policy=resources.validate(raw)
        with self.wake:
            if self.stopping:
                raise ValueError('Лаборатория завершает работу')
            if (self.thread or (self.tuning or {}).get('running')) and any(policy[k]!=self.policy[k] for k in ('endpoints','modelCpu','queue','pins','sticky')):
                raise ValueError('Дождитесь завершения активных миров для замены исполнителей')
            if not resources.limits(self.hardware,policy,self.calibrated)['worlds']:
                raise ValueError('После резерва модели нужен хотя бы один работник мира')
            write(self.resource_path,dict(machine=self.hardware['machine'],policy=policy))
            self.policy=policy
            self.resource_error=None
            self.changes.append(dict(time=time.time(),mode=policy['mode'],limits=resources.limits(self.hardware,policy,self.calibrated),
                                     boundary='next admission'))
            self.wake.notify_all()
            return self.resource_status()

    def enqueue(self, plan, *, preview_opening=False):
        if preview_opening and (not isinstance(plan,dict) or 'ordinaryNpcCount' not in plan or 'hiring' in plan):
            raise ValueError('Выберите обычную партию')
        if isinstance(plan, dict) and 'hiring' in plan:
            from research_hiring import enqueue
            return enqueue(self, plan)
        scenario, model, arms = expand(plan, self.workspace)
        # All arms pass actual C# validators before publishing any queued jobs.
        with tempfile.TemporaryDirectory(prefix='.validate-', dir=self.workspace) as temporary:
            stage = Path(temporary)
            write(stage/'inputs/scenario.json', scenario)
            if model is not None:
                write(stage/'inputs/model.json', model)
            source_economy = None if 'economyData' in plan else economy_source(plan, self.workspace)
            baseline = copy.deepcopy(plan['economyData']) if 'economyData' in plan else read(source_economy)
            for arm in arms:
                for name in ('controllers', 'setup', 'ordinary', 'electionPolicy', 'scenario'):
                    if arm.get(name) is None:continue
                    write(stage/f"inputs/{arm['id']}/{name}.json", arm[name])
                economy_path = stage/f"inputs/{arm['id']}/economy.json"
                if source_economy is not None and arm['economy']==baseline:
                    economy_path.parent.mkdir(parents=True, exist_ok=True)
                    economy_path.write_bytes(source_economy.read_bytes())
                else:
                    write(economy_path, arm['economy'])
                    if isinstance(arm['economy'].get('vNext'), dict) and arm['economy']!=baseline:
                        refresh_projection(economy_path)
                if arm.get('ordinary') is not None and arm['economy'].get('vNext'):
                    full=ROOT/'config/vnext/balance.b1.json' if plan['economy'] in ORDINARY_PROFILES else source(plan['economy'],self.workspace).parent/'balance.b1.json'
                    if not full.is_file() or digest(full)!=arm['economy']['vNext']['fullBalanceSha256']:
                        raise ValueError('Ordinary full balance/profile mismatch')
                    (stage/f"inputs/{arm['id']}/balance.b1.json").write_bytes(full.read_bytes())
                sample = dict(arm=arm['id'], factors=arm['factors'], mode=arm.get('mode',plan['mode']), seed=plan['seeds'][0], ticks=plan['ticks'], **runner_protocol(plan,arm))
                code, _ = self.executor('validate-'+arm['id'], 45, stage/'checks',
                                        [*command(stage, sample, stage/'unused'), '--validate-only', 'true'])
                if code:
                    detail = (stage/'checks'/('validate-'+arm['id']+'.stderr.log'))
                    raise ValueError('Runner rejected '+arm['id']+': '+(detail.read_text(encoding='utf-8')[-3000:] if detail.exists() else str(code)))
                if preview_opening:
                    log = (stage/'checks'/('validate-'+arm['id']+'.stdout.log')).read_text(encoding='utf-8')
                    row = next((line[8:] for line in log.splitlines() if line.startswith('OPENING ')), None)
                    if not row:
                        raise ValueError('Предпросмотр недоступен для этой версии экономики')
                    return json.loads(row)
            key = plan['id'] + '-' + uuid.uuid4().hex[:10]
            folder = self.workspace/key
            folder.mkdir()
            # Snapshot validated inputs, not the possibly edited source files.
            shutil.copytree(stage/'inputs', folder/'inputs')
            shutil.copytree(stage/'checks', folder/'validation') if (stage/'checks').exists() else None
        write(folder/'plan.json', plan)
        record_world, economy_sample = recording_of(plan)
        jobs = [dict(id=f"{arm['id']}-s{seed}-r{repeat}", arm=arm['id'], factors=arm['factors'],
                     seed=seed, repeat=repeat, ticks=plan['ticks'], mode=arm.get('mode',plan['mode']), profile=plan.get('profile',False),recordWorld=record_world,economySample=economy_sample,recording=plan.get('recording'),status='queued', attempt=0, **runner_protocol(plan,arm))
                for arm in arms for seed in plan['seeds'] for repeat in range(plan['repetitions'])]
        from research_workspace import binary_hashes
        from research_evidence import environment
        build = runner_build(self.workspace)
        s = dict(id=key,name=plan['title'].strip() if isinstance(plan.get('title'), str) else plan['id'],archived=False, createdSeconds=int(time.time()), plan=copy.deepcopy(plan), jobs=jobs,
                 commit=build['commit'],commitVerified=build['commit'] is not None,commitDirty=self.commit_dirty,
                 build=build,binaries=binary_hashes(),environment=environment(),
                 inputs={p.relative_to(folder).as_posix(): digest(p) for p in sorted((folder/'inputs').rglob('*.json'))})
        with self.lock:
            self.series.append(s)
            self.save()
        return key

    def pause(self):
        with self.lock:
            self.paused = True
            self.wake.notify_all()

    def request_stop(self):
        with self.lock:
            self.stopping = self.paused = True
            if getattr(self,"cancel_probe",None):
                self.cancel_probe.set()
            self.wake.notify_all()
            for series in self.series:
                if 'hiring' not in series['plan'] and any(job['status'] == 'running' for job in series['jobs']):
                    self.views.control(series['id'], 'cancelled')

    def start(self, retry=False):
        with self.lock:
            if self.stopping or (self.tuning or {}).get('running'):
                raise ValueError('Идёт остановка или подбор ресурсов')
            if retry:
                for s in self.series:
                    for j in s['jobs']:
                        if not s.get('archived') and j['status'] in ('failed', 'interrupted','cancelled','timeout'):
                            j['status'] = 'queued'
                            j.pop('resumeAttempt', None)
            self.paused = False
            self.wake.notify_all()
            self.save()
            if self.thread is None or not self.thread.is_alive():
                self.thread = threading.Thread(target=self.drain, daemon=False)
                self.thread.start()

    def drain(self):
        from research_model_lease import SeriesLease
        leases={}
        while True:
            with self.wake:
                running={(a['series'],a['job']) for a in self.active.values()}
                waiting=[(s,j) for s in self.series if not s.get('archived') for j in s['jobs']
                         if j['status']=='queued' and (s['id'],j['id']) not in running] if not self.paused else []
                retained={series_id for series_id,_ in running}
                retained.update(s['id'] for s,_ in waiting)
                closing=[leases.pop(key) for key in list(leases) if key not in retained]
                close_pool=(self.pool.service is not None and
                            not any(a['model'] for a in self.active.values()) and
                            not any(j.get('mode')=='hybrid' for _,j in waiting))
                self.wait_reason=None
                if not closing and not close_pool:
                    if not waiting:
                        if self.active:
                            self.wake.wait()
                            continue
                        self.thread=None
                        return
                    series,job=waiting[0]
                    for a in self.active.values():
                        sample=resources.progress(self.workspace/a['series']/'runs'/a['job']/str(a['attempt']))
                        a['peakMiB']=(sample.get('peakWorkingSetBytes') or 0)//resources.MIB
                    grant,self.wait_reason=resources.admission(self.hardware|self.monitor.sample(),self.policy,
                        list(self.active.values()),job,self.calibrated,plan=series['plan'],count=len(waiting)+len(self.active))
                    if grant is None:
                        if not self.interactive and not self.active:
                            self.paused=True
                        else:
                            self.wake.wait(1)
                        continue
                    token=uuid.uuid4().hex
                    job.update(status='running',attempt=job['attempt']+1)
                    grant.update(runnersAtStart=len(self.active)+1,series=series['id'],job=job['id'],
                                 attempt=job['attempt'],model=job.get('mode')=='hybrid',token=token)
                    self.active[token]=grant
                    self.save()
                    lease=leases.setdefault(series['id'],SeriesLease())
                    threading.Thread(target=self.worker,args=(series,job,copy.deepcopy(job),lease,
                        copy.deepcopy(self.policy),grant.copy()),daemon=False).start()
                    continue
            # Ожидание внешнего процесса не блокирует команды паузы и отмены.
            for lease in closing:
                try:
                    lease.close()
                except (OSError,subprocess.SubprocessError) as error:
                    self.resource_error=str(error)
            if close_pool:
                self.pool.close()

    def worker(self,s,j,job,lease,policy,grant):
        try:
            self.run_job(s,j,job,lease,policy,grant)
        except Exception as error:
            with self.lock:
                if j['status']=='running':
                    j.update(status='failed',error=str(error))
                else:
                    s['publicationError']=str(error)
                self.save()
        finally:
            self.pool.cancel(grant['token'])
            with self.wake:
                self.active.pop(grant['token'])
                self.wake.notify_all()

    def run_job(self,s,j,job,lease,policy,grant):
        folder = self.workspace/s['id']
        out = folder/'runs'/job['id']/str(job['attempt'])
        cmd = []
        meta = {}
        code = None
        phase = 'configuration'
        lease_warning = None
        try:
            from research_workspace import binary_hashes,validate_recording
            if s.get('binaries',{})!=binary_hashes():raise ValueError('Runner binaries changed; create a new series')
            if any(digest(folder/p) != h for p, h in s['inputs'].items()):
                raise ValueError('Validated input snapshot was changed')
            cmd = command(folder, job, out)
            pooled=(self.executor is run_checked and job.get('mode')=='hybrid' and
                    '--ranked-choice' not in cmd and '--model-config' in cmd)
            if pooled:
                self.pool.start(policy,self.hardware['gpus'])
                with self.lock:
                    if self.stopping or (out/'control.json').exists() and read(out/'control.json')['action']=='cancelled':
                        raise InterruptedError('Отмена до запуска модели')
                    slot_env=self.pool.register(grant,out)
            if '--ranked-choice' not in cmd and job.get('mode')=='hybrid' and not job.get('strategy'):
                try:
                    with self.publish_lock:
                        retain=lease.switch(s['id'], folder, job, cmd)
                    if retain:
                        cmd += ['--series-model-lease','true']
                except (OSError, ValueError) as error:
                    phase = 'model-unavailable'
                    if job.get('modelStudy') == 'stop' or '--matched-choice' in cmd:
                        raise
                    lease_warning = str(error)
                    cmd += ['--series-model-lease','true']
            phase = 'runner'
            with self.lock:
                # У старых городских планов без явного предела также нет скрытого таймера.
                plan = s['plan']
                if 'ordinaryNpcCount' in plan and 'timeoutSeconds' not in plan:
                    plan = dict(plan, timeoutSeconds=None)
                budget = run_budget(plan, job, folder, self.series, interactive=self.interactive)
                j['timeoutSeconds'] = budget
                if self.interactive:
                    j['budgetSource'] = job['budgetSource']
                self.save()
            watch = (self.interactive or budget is None) and self.executor is run_checked and '--progress' in cmd
            options = dict(lab_progress=out/'run-progress.json') if watch else {}
            build = runner_build(self.workspace)
            passport=dict(sha=build['commit'],commitDirty=self.commit_dirty,build=build,binaries=s.get('binaries'),hardware=self.hardware|resources.memory()|self.monitor.sample(),
                          requested=policy,granted={k:v for k,v in grant.items() if k!="token"},changes=self.changes[-16:],started=time.time())
            write(out.parent/(out.name+'-resources.json'),passport)
            if self.executor is run_checked:
                options['child_env']={'DELSK_WORKERS':str(grant['workers']), 'DELSK_COMMIT':build['commit'] or 'unverified'}
                if pooled:
                    options['child_env'].update(slot_env)
                    passport['executors']=self.pool.snapshot()
                if 'hiring' not in job:
                    write(out/'resources.json',passport)
            with self.monitor.track(passport.setdefault('measured',{})):
                code, meta = self.executor(job['id']+'-a'+str(job['attempt']), budget, folder/'checks', cmd, **options)
            if 'DELSK_SLOTS' in options.get('child_env',{}):
                passport['executors']=self.pool.finish(grant['token'])
            passport.update(finished=time.time(),progress=resources.progress(out),exitCode=code,changes=self.changes[-16:])
            write(out.parent/(out.name+'-resources.json'),passport)
            if out.is_dir():
                write(out/'resources.json',passport)
            if lease_warning is not None:
                meta['seriesLeaseWarning'] = lease_warning
            try:
                start_tick = read(out/'run-progress.json')['startTick']
            except (OSError, ValueError, KeyError):
                start_tick = None
            with self.lock:
                j.setdefault('attemptOrigins', {})[str(job['attempt'])] = job.get('resumeAttempt')
                if start_tick is not None:
                    j.setdefault('attemptStartTicks', {})[str(job['attempt'])] = start_tick
            if job.get('resumeAttempt') and (out/'run-progress.json').is_file():
                try:
                    merge_samples(out.with_name(str(job['resumeAttempt'])), out)
                except (OSError, ValueError, KeyError) as error:
                    if code == 0:
                        phase = 'export'
                        raise
                    meta['sampleMergeError'] = str(error)
            if code==124:
                reason = meta.get('budget', {}).get('reason')
                raise TimeoutError({'heartbeat-lost': 'Пропал heartbeat на паузе',
                                    'resume-timeout': 'Runner не подтвердил продолжение за 10 с',
                                    'cancel-timeout': 'Не удалось завершить отмену за 60 с',
                                    'active-limit': f'Истёк лимит активного времени {budget} с'
                                   }.get(reason, f'Истёк лимит {budget} с на всю попытку'))
            if code==2:
                with self.lock:j.update(status='cancelled',result=out.relative_to(self.workspace).as_posix(),command=cmd)
                raise InterruptedError('Researcher cancelled')
            if code:
                raise ValueError(f'Процесс Runner завершился с кодом {code}')
            phase = 'export'
            if self.executor is run_checked and '--compress-controller-turns' in cmd:
                if not read(out/'export-complete.json').get('complete'):
                    raise ValueError('Архив истории не закрыт')
                if job.get('indexedHistory'):
                    from research_decision_archive import Archive, NAME
                    with Archive(out/NAME) as archive:
                        closed = read(out/'export-complete.json')
                        if closed.get('controllerHistory') != NAME or closed.get('controllerDecisionTurns') != len(archive.rows):
                            raise ValueError('Неполный архив решений')
            if job.get('recordWorld'):validate_recording(out)
            if 'hiring' in job:
                from research_hiring import measure as measure_hiring
                metrics = measure_hiring(out)
            else:
                metrics = measure(out)
            with self.lock:
                j.update(status='succeeded', metrics=metrics, result=out.relative_to(self.workspace).as_posix(), check=meta, command=cmd, artifacts=[p.name for p in sorted(out.iterdir()) if p.suffix in ('.json','.jsonl','.csv')])
                j.setdefault('attemptOrigins', {})[str(job['attempt'])] = job.get('resumeAttempt')
                j.pop('error', None)
                j.pop('modelStudyResult', None)
        except Exception as error:
            status='cancelled' if isinstance(error,InterruptedError) else 'timeout' if isinstance(error,TimeoutError) else 'failed'
            kind = status if status != 'failed' else phase
            process_code = meta.get('exit_code', code)
            reason_code = ('ResearcherCancelled' if status == 'cancelled' else 'RunTimeLimit' if status == 'timeout'
                           else f'RunnerExit{process_code}' if phase == 'runner' and process_code is not None else type(error).__name__)
            stderr = folder/'checks'/f"{job['id']}-a{job['attempt']}.stderr.log"
            diagnostic = attempt_diagnostic(out, job, kind, reason_code, str(error), meta, stderr)
            model_result = None
            if job.get('modelStudy'):
                try:
                    model_result = read_metadata(out/'model-study.json')
                except (OSError, ValueError):
                    pass
            with self.lock:
                j.pop('modelStudyResult', None)
                if model_result is not None:
                    j['modelStudyResult'] = model_result
                j.update(status=status, error=diagnostic['message'],result=out.relative_to(self.workspace).as_posix(),command=cmd)
                j.setdefault('diagnostics', {})[str(job['attempt'])] = diagnostic
                j.setdefault('attemptOrigins', {})[str(job['attempt'])] = job.get('resumeAttempt')
        with self.lock:
            j['logs'] = [p.relative_to(self.workspace).as_posix() for p in
                         sorted((folder/'checks').glob(job['id']+'-a'+str(job['attempt'])+'.*')) if p.is_file()]
            self.save()
            series_id=s['id']
        with self.publish_lock:
            publication_error = None
            try:
                with self.lock:
                    # Другие попытки ещё заменяют heartbeat и файлы контрольных точек.
                    size=0
                    for path in folder.rglob('*'):
                        try:
                            if not path.is_symlink() and path.is_file() and path.suffix!='.tmp':
                                size+=path.stat().st_size
                        except FileNotFoundError:
                            continue
                    s['bytes']=size
                    write(folder/'series.json', s)
                self.export_summary(folder, self.compare([series_id]))
                self.publish_science(series_id)
            except (OSError, ValueError, KeyError) as error:
                publication_error = str(error)
            with self.lock:
                if publication_error is None:
                    s.pop('publicationError', None)
                else:
                    s['publicationError'] = publication_error
                self.save()

        if exports := getattr(self, 'exports', None):
            exports.finished(series_id, j)

    def retry_jobs(self, series_id, job_id=None):
        with self.lock:
            series=next((item for item in self.series if item['id']==series_id), None)
            if series is None or series.get('archived'):
                raise ValueError('Исследование не найдено или находится в архиве')
            found=False
            for job in series['jobs']:
                if job_id is not None and job['id']!=job_id:
                    continue
                if job['status'] in ('failed','interrupted','cancelled','timeout'):
                    job['status']='queued'
                    job.pop('error', None)
                    job.pop('resumeAttempt', None)
                    found=True
            if not found:
                raise ValueError('Нет прогона, который можно повторить')
            self.save()
        self.start()

    def resume_job(self, series_id, job_id, attempt):
        with self.lock:
            series = self.views.series(series_id)
            job = next((row for row in series['jobs'] if row['id'] == job_id), None)
            if series.get('archived') or job is None or job['status'] not in ('interrupted','cancelled','timeout','failed'):
                raise ValueError('Этот прогон нельзя возобновить')
            previous = self.workspace/series_id/self.views.attempt(series_id, job_id, attempt)
            available = checkpoint_files(previous)
            if not permits_resume(series, job) or not available:
                raise ValueError('У попытки нет контрольной точки для возобновления')
            if previous.resolve() != previous:
                raise ValueError('Недопустимый путь к точке восстановления')
            job.update(status='queued', resumeAttempt=int(attempt))
            job.pop('error', None)
            self.save()
        self.start()

    def publish_science(self, series_id):
        from research_experiment import publish
        publish(self, series_id)

    def export_summary(self, folder, summary):
        import csv
        write(folder/'summary.json', summary)
        with (folder/'summary.csv').open('w', encoding='utf-8-sig', newline='') as stream:
            writer = csv.writer(stream)
            writer.writerow(['series','arm','metric','n','mean','median','minimum','maximum','iqr'])
            for group in summary['groups']:
                for metric, value in group['metrics'].items():
                    writer.writerow([group['series'],group['arm'],metric,*[value[k] for k in ('n','mean','median','minimum','maximum','iqr')]])

    def compare(self, selected):
        def measured(job):
            return job['metrics'].get('comparisonMetrics', job['metrics'])
        def eligible(job):
            if job['status']!='succeeded' or job.get('mode')=='hybrid' and job.get('resumeAttempt'):
                return False
            if job.get('strategy'):
                info=job['metrics'].get('strategy') or {}
                return bool(info.get('actors')) and all(a['applied']>0 for a in info['actors'])
            return True
        with self.lock:
            groups = []
            for s in self.series:
                if s['id'] not in selected:
                    continue
                for arm in dict.fromkeys(j['arm'] for j in s['jobs']):
                    jobs = [j for j in s['jobs'] if j['arm'] == arm and eligible(j)]
                    metrics = {k: spread([measured(j)[k] for j in jobs if type(measured(j).get(k)) in (int, float)])
                               for k in sorted({k for j in jobs for k in measured(j) if type(measured(j)[k]) in (int, float)})}
                    factors = next(j.get('factors', {}) for j in s['jobs'] if j['arm']==arm)
                    arm_job=next(j for j in s['jobs'] if j['arm']==arm)
                    groups.append(dict(series=s['id'], arm=arm, factors=factors, complete=len(jobs), metrics=metrics,
                                       mode=arm_job.get('mode',s['plan']['mode']),strategy=arm_job.get('strategy'),
                                       electionPolicy=s['plan'].get('electionPolicy'), measurementTick=s['plan'].get('measurementTick')))
            pairs = []
            for left,right in itertools.combinations(groups,2):
                a = next(s for s in self.series if s['id']==left['series'])
                b = next(s for s in self.series if s['id']==right['series'])
                from research_workspace import compatible
                if not compatible(self,a,b,left['arm'],right['arm']):
                    continue
                aj = {(j['seed'],j['repeat']):j for j in a['jobs'] if j['arm']==left['arm'] and eligible(j)}
                bj = {(j['seed'],j['repeat']):j for j in b['jobs'] if j['arm']==right['arm'] and eligible(j)}
                keys = sorted(aj.keys() & bj.keys())
                common = left['metrics'].keys() & right['metrics'].keys()
                pairs.append(dict(left=[left['series'],left['arm']],right=[right['series'],right['arm']],
                    pairs=len(keys),independentSeeds=len({k[0] for k in keys}),
                    declaredContrasts=dict(mode=[left['mode'],right['mode']],
                        modelConfigurationHashes=[series['inputs'].get('inputs/model.json') if arm['mode']=='hybrid' else None
                                                  for series,arm in ((a,left),(b,right))],
                        factors=sorted({f['path'] for s in (a,b) for f in s['plan']['factors']})),
                    differences={m:spread([measured(bj[k])[m]-measured(aj[k])[m] for k in keys
                        if type(measured(aj[k]).get(m)) in (int,float) and type(measured(bj[k]).get(m)) in (int,float)]) for m in sorted(common)}))
            return dict(groups=groups, pairedRightMinusLeft=pairs, scope='Research-only aggregates; paired analysis requires identical inputs except the declared factors. Repeated algorithmic seeds are replicas, not independent samples.')


def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--output', type=Path, default=Path('artifacts/lab'))
    p.add_argument('--plan', type=Path)
    p.add_argument('--run', action='store_true', help='Drain the persisted queue without the UI')
    p.add_argument('--port', type=int, default=8765)
    p.add_argument('--prepare', action='store_true', help='Bounded restore/build of the shared runner before starting')
    p.add_argument('--launch-receipt', type=Path, help=argparse.SUPPRESS)
    p.add_argument('--installed', action='store_true', help='Use a packaged runner and .NET Runtime without an SDK')
    p.add_argument('--open-browser', action='store_true', help='Open this laboratory, or reopen the already running host')
    p.add_argument('--restart', action='store_true', help='Остановить текущую попытку и обновить лабораторию')
    p.add_argument('--client-build', help=argparse.SUPPRESS)
    p.add_argument('--client-catalog', help=argparse.SUPPRESS)
    a = p.parse_args(argv)
    client = {}
    if a.client_build or a.client_catalog:
        if not re.fullmatch('[a-f0-9]{32}', a.client_build or '') or not re.fullmatch('[a-f0-9]{64}', a.client_catalog or ''):
            p.error('Неверные идентификаторы сборки клиента')
        client = dict(build=a.client_build, catalog=a.client_catalog)
    if a.restart:
        if a.run or a.plan:
            p.error('--restart несовместим с --run и --plan')
        a.open_browser = True
        a.prepare = not a.installed
    receipt = a.launch_receipt.resolve() if a.launch_receipt is not None else None
    def report(**data):
        if receipt is not None:
            write(receipt, data)
    if a.installed and a.prepare:
        p.error('Installed laboratory cannot compile the runner')
    if sys.version_info < (3, 10):
        report(status='error', message='Нужен Python 3.10 или новее.')
        say('Нужен Python 3.10 или новее. Сейчас ' + '.'.join(map(str, sys.version_info[:3])) + '. Установите его с https://www.python.org/downloads/ . Экономику считает .NET.', sys.stderr)
        return 1
    if not 0 <= a.port <= 65535:
        p.error('Port must be 0..65535 (0 selects an available port)')
    os.chdir(ROOT)
    os.environ['DELSK_COMMIT'] = 'unverified'
    # One writer per queue, across browser/CLI instances; released automatically on crash.
    owner = (a.output.resolve()/'host.lock')
    owner.parent.mkdir(parents=True,exist_ok=True)
    from research_lab_launch import ForeignHost, fresh, reopen, replace_idle, running_host, stop_host
    lock = owner.open('a+b')
    def acquire():
        from research_lab_launch import lock_queue
        lock_queue(owner,lock)
    failure_record = owner.parent/'startup'/'last-error.json'
    try:
        acquire()
    except OSError:
        try:
            if a.run or a.plan or not (a.open_browser or receipt):
                raise ValueError('Лаборатория уже использует эту папку.')
            deadline = time.monotonic() + (405 if receipt else 15)
            while True:
                host = running_host(owner.parent, client, a.installed)
                if host:
                    if a.restart:
                        say('Останавливаю прежнюю лабораторию. Активная попытка сохранит доступные данные.')
                        stop_host(owner.parent, host)
                    else:
                        if a.prepare and not fresh(owner.parent):
                            host['stale'] = True
                        if not host['stale'] or not replace_idle(owner.parent, host, client):
                            reopen(owner.parent, report, a.open_browser, host)
                            lock.close()
                            return 0
                        say('Обновляю свободную лабораторию из локальных файлов.')
                        a.prepare = not a.installed
                    # Вкладки на том же loopback-адресе смогут получить новый ключ.
                    a.port = int(host['url'].rstrip('/').rsplit(':',1)[1])
                    break
                if time.monotonic() >= deadline or failure_record.is_file():
                    raise ValueError('Владелец очереди не подтвердил готовность. Проверьте журналы запуска.')
                time.sleep(.25)
            deadline = time.monotonic() + 165
            while True:
                try:
                    acquire()
                    break
                except OSError:
                    if time.monotonic() >= deadline:
                        raise ValueError('Владелец очереди не освободил каталог за 165 с. Второй сервер не запущен.')
                    time.sleep(.2)
        except (ValueError, KeyError, OSError, ForeignHost) as error:
            lock.close()
            report(status='error', message=str(error))
            say(str(error), sys.stderr)
            return 2
    lab = None
    try:
        from research_lab_launch import prepare, require_runner, require_runtime
        failure_record.unlink(missing_ok=True)
        if a.prepare:
            prepare(a.output.resolve())
        if a.installed:
            require_runtime()
        require_runner()
        lab = Lab(a.output, interactive=not a.run)
        if a.plan:
            print('Queued:', lab.enqueue(read(a.plan)))
        if a.run:
            lab.start()
            while True:
                with lab.lock:
                    t = lab.thread
                if t is None:
                    break
                t.join(.2)
            return int(any(j['status'] != 'succeeded' for s in lab.series for j in s['jobs']))
        from research_lab_server import serve
        restart_port = serve(lab, a.port, a.open_browser, installed=a.installed, client=client,
                             ready=lambda **host: report(status='ready', **host))
        if restart_port:
            # Новый интерпретатор читает изменённые модули с диска.
            lock.close()
            os.execv(sys.executable, [sys.executable, str(ROOT/'scripts/research_lab.py'), '--output', str(owner.parent),
                                      '--port', str(restart_port), '--installed' if a.installed else '--prepare', '--open-browser',
                                      *(['--client-build', client['build'], '--client-catalog', client['catalog']] if client else [])])
        return 0
    except (ValueError, OSError, subprocess.SubprocessError) as error:
        report(status='error', message=str(error))
        write(failure_record, {'message':str(error)})
        say('Не удалось запустить лабораторию: '+str(error), sys.stderr)
        return 1
    finally:
        if lab is not None and (pending := lab.thread) is not None and pending.is_alive():
            # Даже при ошибке завершения lock остаётся у живого владельца очереди.
            lab.owner_lock = lock
        else:
            lock.close()


if __name__ == '__main__':
    sys.exit(main())
