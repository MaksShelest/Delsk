"""Приёмка компактного набора E6.A. Запуск из корня без симуляции или сети."""
import argparse
from collections import Counter
import csv
from hashlib import sha256
import json
from pathlib import Path
import re
import statistics

from worlds import CASES

DOCS = Path('docs/research/e6-a')
BASE = '071953af76c1c8d540c96cfa1a0f0615818d1134'
TOOLS = '534a66a267c757cbe76de5a238a6879e1e169122'
FIELDS = set(('id title category priority evidence subsystem location commit symptom actual expected '
              'conditions cause proof reproduce impact scope fix risks tests dependencies').split())


def digest(path):
    h = sha256()
    with Path(path).open('rb') as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b''):
            h.update(chunk)
    return h.hexdigest()


def read(name):
    return json.loads((DOCS / name).read_text(encoding='utf-8'))


def table(name):
    with (DOCS / (name + '.csv')).open(encoding='utf-8', newline='') as f:
        return list(csv.DictReader(f))


def write(name, data):
    text = json.dumps(data, ensure_ascii=False, indent=2)
    (DOCS / name).write_text(text + '\n', encoding='utf-8')


def catalog():
    cards = []
    for path in sorted(DOCS.glob('*-issues.json')):
        for index, row in enumerate(read(path.name)):
            assert set(row) == FIELDS and row['commit'] == BASE, row['id']
            assert all(row[k] for k in FIELDS - {'dependencies'})
            assert row['priority'] in ('P0', 'P1', 'P2', 'P3')
            assert row['evidence'] in ('CONFIRMED', 'STRONG EVIDENCE', 'HYPOTHESIS',
                                       'NOT REPRODUCED', 'DISPROVED', 'UNKNOWN')
            summary = {k: row[k] for k in ('id', 'priority', 'evidence', 'title')}
            cards.append(dict(**summary, source=path.name, index=index))
    assert len(cards) == len({row['id'] for row in cards})
    return sorted(cards, key=lambda x: (x['priority'], x['id']))


def inputs():
    files = [Path('tests/Simulation.Tests/E6aMeasurementTests.cs'),
             Path('config/vnext/balance.b1.json'), Path('config/vnext/economy.i4-mobile-equipment.json'),
             Path('config/vnext/economy-catalog.json'), Path('scenarios/baseline-controllers.json')]
    files.extend(Path('scenarios/vnext') / (name + '.json') for name in {v[0] for v in CASES.values()})
    for folder in [Path('scripts/e6a'), *Path('tools').glob('E6*')]:
        for f in folder.rglob('*'):
            if f.suffix in ('.cs', '.py', '.csproj') or f.name == 'packages.lock.json':
                if not set(f.parts).intersection({'bin', 'obj', '__pycache__'}):
                    files.append(f)
    return {f.as_posix(): digest(f) for f in sorted(files)}


def index():
    cards = catalog()
    write('findings.json', dict(count=len(cards), priorities=Counter(r['priority'] for r in cards),
                                evidence=Counter(r['evidence'] for r in cards), cards=cards))
    cases = []
    goals = ['База тракта', 'Автоматизация на тракте', 'База долины', 'Автоматизация в долине',
             'Чувствительность к seed', 'Десять предпринимателей']
    for (name, (area, v, seed, npc, end)), goal in zip(CASES.items(), goals, strict=True):
        cases.append(dict(id=name, goal=goal, map=area.replace('-', '_'), profile=f'real-economy-v1-{v}',
                          seed=seed, ticks=end, npc=npc, algorithmicHuman=1,
                          command=f'python3 scripts/e6a/worlds.py "$root" {name}',
                          result='worlds.json + experiments.csv', limitation='Один мир при данных условиях'))
    cases += [
        dict(id='F', goal='Совместные ограничения и независимый повтор M2', like='M2', ticks=7000,
             command='dotnet tools/E6Flow/bin/Release/net10.0/E6Flow.dll "$root"',
             result='repeat.json', limitation='Один профиль и три маршрута, наблюдения после тика'),
        dict(id='K', goal='Контроль записи, параллельности, загрузки и повтора', like='M2', ticks=4400,
             command='python3 scripts/e6a/continuity.py "$root"', result='continuity.json',
             limitation='Граница 800. Replay не исполняет контроллеры. Режимы указаны в скрипте'),
        dict(id='D0', goal='Инвестиционное намерение и результат', like='M2', ticks=4480,
             command='dotnet tools/E6Decisions/bin/Release/net10.0/E6Decisions.dll "$root/profiles/real-v1-8.json" "$root/D0"',
             result='decision-prefix.json + decision-study.json', limitation='Один префикс, четыре продолжения с тестовым адаптером'),
        dict(id='R,N', goal='Предел и управление, контроль без выдачи активов', ticks=14261,
             command='dotnet tools/E6Reference/bin/Release/net10.0/E6Reference.dll',
             result='reference-manifest.json', limitation='Включены повтор и ранняя остановка. Подробности и различия в манифесте серии')
    ]
    outputs = {p.name: digest(p) for p in sorted(DOCS.iterdir())
               if p.is_file() and p.suffix != '.md' and p.name != 'manifest.json'}
    write('manifest.json', dict(version='E6.A/1', base=BASE, diagnostics=TOOLS,
          tree='Добавлялись изолированные инструменты, тесты и документы. Игровые файлы и входы соответствуют base.',
          runtime='Linux x64, .NET SDK 10.0.401, runtime 10.0.12, Python 3.12.14, Release',
          settings=dict(difficulty='Medium', decisionIntervalTicks=5, reserveMinor=6000,
                        researchHuman='algorithmic', ballot='self', continueAfterVictory=True,
                        recording='M1–M6 gzip, progress, host-profile, economy-diagnostics, economy-sample'),
          protocol='REPRODUCIBILITY.md', experiments=cases, researchTicks=sum(a['ticks'] for a in cases),
          unitProbes='AR-01 и E6aMeasurementTests вне исследовательских тиков',
          sourcesSha256=inputs(), dataSha256=outputs))


def verify_values():
    experiments = table('experiments')
    assert [r['world'] for r in experiments] == list(CASES)
    assert sum(int(x['ticks']) for x in experiments) == 39000
    worlds = read('worlds.json')['worlds']
    for exp, world in zip(experiments, worlds, strict=True):
        name = exp['world']
        assert world['id'] == name and world['status'] == 'succeeded'
        def select(file, key='world'):
            return [r for r in table(file) if r[key] == name]
        actor_rows = select('actors')
        assert len(actor_rows) == int(exp['actors'])
        for chunk in (actor_rows, select('time-windows'), select('city-windows')):
            for k in ('lineTicks', 'enabledTicks', 'advancedTicks', 'workPoints', 'starvedTicks', 'harvest',
                      'outputUnits', 'productSalesUnits', 'productSalesMinor', 'processingMinor', 'ownerLoadedTicks'):
                assert sum(int(r[k]) for r in chunk) == int(exp[k]), (name, k)
        assert statistics.median(int(r['outputUnits']) for r in actor_rows) == float(exp['median'])
        for k, num, den in [('activePct', 'advancedTicks', 'lineTicks'), ('enabledPct', 'advancedTicks', 'enabledTicks'),
                            ('nominalPct', 'workPoints', 'lineTicks'), ('starvedPct', 'starvedTicks', 'lineTicks'),
                            ('localPct', 'localMinor', 'productSalesMinor')]:
            factor = 1 if k == 'nominalPct' else 100
            assert round(factor * int(exp[num]) / int(exp[den]), 4) == float(exp[k]), (name, k)
        for r in select('prefixes'):
            selected = [x for x in select('city-windows') if int(x['end']) <= int(r['end'])]
            assert sum(int(x['outputUnits']) for x in selected) == sum(map(int, r['unitsByActor'].split('|')))
        assert sum(int(x['count']) for x in select('rejections')) == int(exp['rejections'])
        assert sum(int(x['delivered']) for x in select('logistics')) == int(exp['autoVolume'])
        m, = select('market-summary', 'run')
        assert m['local'] == exp['localMinor'] and m['salesProducts'] == exp['productSalesMinor']
        assert int(m['ownerCapital']) + int(m['municipalCapital']) == int(exp['cityCapitalMinor'])
        z, = select('metrics-current')
        assert z['hash'] == world['stateHash'] and z['zipIndustry'] == 'False'
        assert z['inVolume'] == exp['autoVolume'] and z['routeCycles'] == exp['completed']
        assert z['flowDelivered'] == '0' and z['zipProcessingMinor'] == exp['processingMinor']
        assert sum(int(a['lineTicks']) for a in select('time-windows')) == int(z['lineTicks'])
    assert sum(int(a['missingPersonTicks']) for a in table('metrics-current')) == 522000
    assert sum(int(a['inUnits']) for a in table('metrics-current')) == 5136
    repeat = read('repeat.json')
    for key in ('stateHash', 'controllerStateHash'):
        assert repeat[key] == worlds[1][key]
    for key, n in repeat['totals'].items():
        assert sum(int(x[key]) for x in table('coincidence')) == n
        assert sum(int(x[key]) for x in table('route-phases')) == n
    assert len(table('cycles')) == int(experiments[1]['completed'])
    assert sum(int(x['volume']) for x in table('cycles')) == int(experiments[1]['autoVolume'])
    for stage in ['before', 'after']:
        matched = [r for r in table('owner') if r['stage'] == 'steady' and r['phase'] == stage]
        assert len(matched) == 3 and all(int(r['end'])-int(r['start']) == 500 for r in matched)
    probe = read('architecture-route.json')
    assert probe['failure'] and any('InvalidRoute' in x.get('disk', '') for x in probe['log'])
    k = read('continuity.json')
    assert len({x['world'] for x in k}) == len({x['controllers'] for x in k[:-1]}) == 1
    assert len({x['diagnostics'] for x in k if 'diagnostics' in x}) == 1
    refs = read('reference-manifest.json')
    for path, expected in refs['sha256'].items():
        assert digest(path) == expected, path
    for line in (DOCS/'decision-sha256.txt').read_text().splitlines():
        expected, path = line.split('  ', 1)
        assert digest(path) == expected, path
    d = read('decision-study.json')
    assert d['ticks'] == d['fork'] + len(d['results']) * d['duration']
    assert read('manifest.json')['researchTicks'] == 39000 + repeat['ticks'] + sum(x['ticks'] for x in k) + refs['totalTicks'] + d['ticks'] == 69141


def verify_files(root):
    for world in read('worlds.json')['worlds']:
        folder = root / world['id'] / 'run'
        for file, value in world['rawFiles'].items():
            assert digest(folder/file) == value, (folder, file)
    prefix = (root/'M2/run/metrics.csv').read_bytes().splitlines()[:801]
    for k in read('continuity.json'):
        assert (root/'K'/k['id']/'metrics.csv').read_bytes().splitlines() == prefix, k['id']


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--index', action='store_true', help='Пересобрать только индекс и манифест публикации')
    parser.add_argument('--source', type=Path, help='Проверить также оригиналы этого запуска, включая тайминги')
    args = parser.parse_args()
    if not __debug__:
        parser.error('Запустите без -O для проверки утверждений')
    if args.index:
        index()
    manifest = read('manifest.json')
    assert catalog() == read('findings.json')['cards']
    for path, expected in {**manifest['sourcesSha256'], **{DOCS/k: v for k,v in manifest['dataSha256'].items()}}.items():
        assert digest(path) == expected, path
    for md in DOCS.glob('*.md'):
        for link in re.findall(r'\]\(([^ )]+)', md.read_text(encoding='utf-8')):
            if not link.startswith(('https://', 'http://')):
                assert (md.parent/link.split('#')[0]).exists(), (md, link)
    verify_values()
    if args.source:
        verify_files(args.source)
    print('Сверены M1–M6, K, повтор, эталоны, D0, AR-01, ссылки, файлы и карточки:', len(catalog()))
