"""Печатает плоский JSON-план E2 для импорта в лабораторию."""
import argparse
import json
from pathlib import Path


STAGES = {
    'policy': (3000, 'npc.productionPolicy', ['demand-liquidity-v2']),
    'process': (720, 'world.rebalance', ['control', 'cycle-150', 'wage-10']),
    'wage': (3000, 'world.rebalance', ['control', 'wage-10']),
    'transport': (3000, 'world.rebalance', ['control', 'sputnik-675']),
    'transport-low': (3000, 'world.rebalance', ['control', 'sputnik-450']),
    'joint': (3000, 'world.rebalance', ['control', 'cycle-150-wage-10-sputnik-675']),
    'stress': (20000, None, []),
    'stress-three': (20000, None, []),
}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('stage', choices=STAGES)
    parser.add_argument('--ticks', type=int)
    parser.add_argument('--policy', choices=['control', 'demand-liquidity-v2'], default='control')
    args = parser.parse_args()
    horizon, axis, values = STAGES[args.stage]
    base = Path(__file__).resolve().parents[1]/'e1'/'production-pilot.json'
    plan = json.loads(base.read_text(encoding='utf-8'))
    plan.pop('science')
    plan.pop('timeoutSeconds')
    plan.update(id='e2-'+args.stage, title='E2 · '+args.stage, ticks=args.ticks or horizon,
                seeds=[100] if args.stage=='stress' else [100, 101], factors=[])
    if axis:
        plan['factors'].append(dict(path=axis, values=values))
    if axis != 'npc.productionPolicy' and args.policy != 'control':
        plan['factors'].append(dict(path='npc.productionPolicy', values=[args.policy]))
    if args.stage == 'stress-three':
        plan.update(ordinaryNpcCount=3, seeds=[201], recording='brief',
                    electionPolicy=dict(human='ballot-only', ballot='self', continueAfterVictory=True))
    if args.stage.startswith('stress'):
        plan['timeoutSeconds'] = 12000
    print(json.dumps(plan, ensure_ascii=False, indent=2))


if __name__ == '__main__':
    main()
