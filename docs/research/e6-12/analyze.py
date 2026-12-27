"""Сверка с протоколом и пересчёт по тем же определениям, что в E6.11."""
from pathlib import Path
import sys
import json
from run import HERE, settings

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
        assert json.loads((path/'controllers.json').read_bytes())['cityStrategy']==variant
    kind = {'V13':'entrepreneur-v13-portfolio','V14':'entrepreneur-v14-city'}[policy]
    compare(path, root/path.name, inspect=True, policy=kind, migration=city['migration'], economy=expected)


if __name__ == '__main__':
    for source in sys.argv[2:]:
        measure(Path(source),Path(sys.argv[1]))
