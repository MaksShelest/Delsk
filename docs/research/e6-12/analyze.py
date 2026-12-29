"""Сверка с протоколом и пересчёт по тем же определениям, что в E6.11."""
from pathlib import Path
import sys
import json
from run import HERE, settings, strategy

sys.path.insert(0,str(HERE.parent/'e6-11'))
from portfolio import compare


def measure(path, root):
    name = path.name.removeprefix('pilot')
    variant = name[0]
    profile, policy, controls = settings(variant)
    folder = path/'run'
    cfg = json.loads((folder/'scenario.json').read_bytes())
    city = cfg['economy']['industry']['city']['policy']
    assert cfg['economy']['nonBlockingTraffic']
    expected = profile.replace('real-', 'real-economy-')
    assert cfg['economyProfileId'] == expected
    assert city['migration'] == controls.pop('migration')
    if variant != 'A':
        assert city['development'] == controls
    assert cfg['economy']['workshops']['industrialPace'] == 4
    if policy == 'V14':
        if (path/'controllers.json').exists():
            assert json.loads((path/'controllers.json').read_bytes())['cityStrategy']==strategy(variant)
        else:
            assert json.loads((folder/'run-progress.json').read_bytes())['startTick']>0
            flags=json.loads((folder/'resolved-settings.json').read_bytes())['entrepreneurFlags']
            assert len(flags)==len(cfg['participants']) and all(f['cityStrategy']==strategy(variant) for f in flags.values())
    kind = {'V13':'entrepreneur-v13-portfolio','V14':'entrepreneur-v14-city'}[policy]
    compare(path, root/path.name, inspect=True, policy=kind, full_history=True, migration=city['migration'], economy=expected)


if __name__ == '__main__':
    for source in sys.argv[2:]:
        measure(Path(source),Path(sys.argv[1]))
