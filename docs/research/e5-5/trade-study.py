"""Парные изменения условий импорта на двух картах. Запускать из корня репозитория."""
import argparse
import json
from pathlib import Path
import subprocess


CASES = {
    # Ограничение обратной перепродажи присутствует во всех вариантах с trade.
    # Один и тот же старый ассортимент и сроки во всех строках до A13plus.
    'A0trade': None,
    'T00': dict(enabled=False),
    'A6': dict(shortagePeriods=0, volumeSwingPercent=0, spreadPercent=160),
    'A7': dict(priceSwingPercent=0),
    'A13': dict(spreadPercent=160),
    'A13stress': dict(spreadPercent=160, shortagePeriods=2, cyclePeriods=4, volumeSwingPercent=60),
    'A13plus': {},
    'D42stress': dict(spreadPercent=160, shortagePeriods=2, cyclePeriods=4, volumeSwingPercent=60),
}


def prepare(folder, key, executable, dest):
    source = folder / ('real-v1-3.json' if key == 'D42stress' else 'real-v1-2.json')
    if CASES[key] is None:
        return source
    config = json.loads(source.read_text())
    content = config['world']['rules']['productionContent']
    # Зафиксированы только условия поставки, а не промышленные цены из другой экономики.
    if key == 'A13plus':
        current = json.loads((folder / 'real-v1-3.json').read_text())
        trade = current['world']['rules']['productionContent']
        prices = {i['id']: i['basePriceMinor'] for i in config['world']['items']}
        premium = dict(steel=40, glass=45, plank=55, gravel=70, asphalt=65, concrete=60,
                       wire=35, beam=50, steel_sheet=40, window=45, motor=40, conveyor=50)
        content['imports'] = trade['imports']
        for row in content['imports']:
            item = row['itemId']
            row['unitPriceMinor'] = (prices[item] * (100 + premium.get(item, 25)) + 99) // 100
    content['trade'] = dict(enabled=True, shortagePeriods=1, cyclePeriods=6, priceSwingPercent=6,
                            volumeSwingPercent=30, spreadPercent=100) | CASES[key]
    config['id'] = 'vnext-lab-custom-1'
    raw = dest / (key + '.raw')
    raw.write_text(json.dumps(config))
    sealed = dest / (key + '.profile')
    subprocess.run(executable + ['--refresh-projection-hash', raw, sealed], check=True)
    return sealed


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dll', type=Path, required=True)
    parser.add_argument('--profiles', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    parser.add_argument('--seed', type=int, default=42)
    parser.add_argument('--ticks', type=int, default=10000)
    parser.add_argument('cases', choices=CASES, nargs='+')
    options = parser.parse_args()
    options.out.mkdir(parents=True, exist_ok=True)
    app = ['dotnet', options.dll]
    for key in options.cases:
        profile = prepare(options.profiles, key, app, options.out)
        result = options.out / (key + '.json')
        scenario = 'long-tract-v3' if key == 'D42stress' else 'long-tract-v2'
        subprocess.run(app + ['--study-e53', 'scenarios/vnext/' + scenario + '.json', profile,
                              str(options.seed), '3', str(options.ticks), 'ordinary', 'detail', result], check=True)
        study = json.loads(result.read_text())
        print(key, study['hash'], study['ms'], flush=True)


if __name__ == '__main__':
    main()
