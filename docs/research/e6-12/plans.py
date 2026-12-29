"""Полные планы лаборатории из тех же переключателей, что у пакетного запуска."""
import json
from run import HERE, settings, strategy, MATRIX


def plan(variant, *, owners=11, seed=42, ticks=10000):
    data = json.loads((HERE.parent/'e6-11/lab.json').read_bytes())
    profile, policy, controls = settings(variant)
    if variant != 'A':
        del data['opening']['industrialTrial']
        data.update(economy=profile.replace('real-', 'real-economy-'),cityTrial=controls)
    if policy=='V14':
        data['cityStrategy']=strategy(variant)
    names = list(map(str,range(1,owners+1)))
    data.update(id='e6-12-'+variant.lower(), seeds=[seed], ticks=ticks, ordinaryNpcCount=owners-1,
                title=f'E6.12 · {variant} · {owners} {policy} · seed {seed} · {ticks} тиков',
                generations=dict.fromkeys(names,policy), marketStyles=dict.fromkeys(names,'standard'))
    return data


if __name__=='__main__':
    dest = HERE/'plans'
    dest.mkdir(exist_ok=True)
    for name in MATRIX:
        (dest/(name+'.json')).write_text(json.dumps(plan(name,ticks=20000 if name=='K' else 10000),ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    for seed in (42,100,101):
        control=plan('J',seed=seed,ticks=20000)
        (dest/f'J{seed}.json').write_text(json.dumps(control,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    for name, args in [('lab',dict(ticks=70000)),('plans/H3',dict(ticks=20000,owners=3)),
                       ('plans/H100',dict(ticks=20000,seed=100)),('plans/H101',dict(ticks=20000,seed=101))]:
        (HERE/(name+'.json')).write_text(json.dumps(plan('H',**args),ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
