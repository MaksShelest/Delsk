"""E6.18.1. Диагностический повтор 23-service. Исходники и готовые DLL не изменяются."""
import argparse
from collections import Counter,defaultdict
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
from logistics import records

HERE=Path(__file__).resolve().parent


def prepare(dst,runner):
    """Добавить регистрацию первого сработавшего условия только в копию агента."""
    if not dst.resolve().is_relative_to(Path('artifacts').resolve()) or dst.resolve().is_relative_to(runner.resolve()):
        raise ValueError('Нужен новый каталог в artifacts вне сборки Runner')
    if not (runner/'Research.Runner.dll').is_file():
        raise ValueError('В каталоге --runner отсутствует Research.Runner.dll')
    dst.mkdir(parents=True,exist_ok=False)
    shutil.copytree(runner,dst/'bin')
    src=dst/'probe'
    shutil.copytree('src/Agents.Algorithmic',src,ignore=shutil.ignore_patterns('obj','bin'))
    agent='Agents.Algorithmic'
    (src/(agent+'.csproj')).write_text('''<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup><Reference Include="Simulation.Core"><HintPath>../bin/Simulation.Core.dll</HintPath></Reference></ItemGroup>
</Project>''')
    owner=src/'EntrepreneurV2'
    def add(file,where,insertion):
        path=owner/file
        code=path.read_text()
        assert code.count(where)==1
        path.write_text(code.replace(where,insertion+'\n        '+where))
    add('EntrepreneurController.cs','Memory.Portfolio?.Observe(o,state);','''if (o.Retail is { Service.IsDefaultOrEmpty:false } mProbe)
            foreach (var p in mProbe.Service)
                if (p.Kind=="plant" && p.Warning>0) Console.Error.WriteLine($"#T {o.Tick} {Actor.Value} {p.Id} {o.Participant.Busy}");''')
    add('Supply.cs','if (l.Service is not {} service','''if (l.Service?.Warning>0)
            Console.Error.WriteLine($"#G {b.Tick} {b.Actor} {l.Id}");''')
    # В этих пяти if нет вложенных дизъюнкций. Сохраняем исходный порядок
    # и короткое замыкание, добавляем отдельную метку перед каждым return.
    path=owner/'Enterprise/ServicePurchase.cs'
    code=path.read_text()
    i=code.index('        if (b.Portfolio')
    j=code.index('        var paid=',i)
    labels=iter('development trade policy mandate preparing full disabled warning industry retail port driving '
                'multiple unsold samples missing recipe bag pending waiting demand stock trip route space'.split())
    def branch(match):
        return '\n'.join('        if ('+gate.strip()+') { Stop("'+next(labels)+'"); return; }'
                         for gate in match.group(1).split('||'))
    checks=re.sub(r'^        if \((.*?)\) return;',branch,code[i:j],flags=re.M|re.S)
    assert next(labels,None) is None
    code=code[:i]+'''        void Stop(string gate)
        {
            var debt=line.Service is {} s ? string.Join(',',s.Parts.Where(p=>p.Due>p.Stock).Select(p=>p.Item)) : "";
            Console.Error.WriteLine($"#S {b.Tick} {b.Actor} {line.Id} {gate} {line.Service?.Warning} {line.Paid} {line.Held} {b.Lines.Length} {debt}");
        }
'''+checks+code[j:]
    path.write_text(code.replace('if (Math.Min(funds,avoided)<=policy.CeilingMinor*q) return;',
        '''Console.Error.WriteLine($"#V {b.Tick} {b.Actor} {line.Id} {item} {q} {avoided} {funds} {policy.CeilingMinor} {profit} {active} {cycle} {service.Condition}");
        if (Math.Min(funds,avoided)<=policy.CeilingMinor*q) { Stop("value"); return; }''')
        .replace('if (covered || best is not {} deal) return;',
        '''if (covered || best is not {} deal) { Stop(covered ? "covered" : "offer"); return; }
        Stop("candidate");'''))
    subprocess.run(['dotnet','build',src,'-c','Release','-m:1','-p:UseSharedCompilation=false'],check=True)
    for ext in ('.dll','.pdb'):
        shutil.copyfile(src/'bin/Release/net10.0'/(agent+ext),dst/'bin'/(agent+ext))


def report(dst,control,reference):
    """Сверить исполнение и разобрать метки. До следующего решения тик 10 000 не доходит."""
    traced=dst/'check'
    def summary(root):
        assert json.loads((root/'cost.json').read_text())['exit']==0
        data=json.loads((root/'run/summary.json').read_text())
        assert data['tick']==10000 and data['status']=='succeeded'
        return data['stateHash']
    assert summary(traced)==summary(reference)
    assert summary(control)!=summary(reference)
    for name in ('commands.jsonl','events.jsonl','ledger.jsonl','decision-journal.jsonl','billing.json'):
        def checksum(root):
            with (root/'run'/name).open('rb') as f:
                h=hashlib.sha256()
                for chunk in iter(lambda:f.read(1<<20),b''):
                    h.update(chunk)
                return h.hexdigest()
        assert checksum(control)==checksum(reference)==checksum(traced),name
    calls,supply,due,values=inspect(traced)
    # Тики наблюдения долга 0..9999 и мониторинга мира 1..10000
    # различаются на число оставшихся открытых эпизодов.
    plants={x['id']['value'] for x in json.loads((reference/'run/final-state.json').read_text())['enterprises']}
    orders={r['command']['commandId']:r['command']['action']['mandate'] for r in records(
        reference/'run/commands.jsonl',re.compile(rb'"kind":"SetSupplyPolicy"'))}
    assigned=defaultdict(list)
    active={}
    episodes=[]
    for row in records(reference/'run/events.jsonl',re.compile(rb'"type":"(MaintenanceDue|MaintenanceSettled|EnterprisePolicySet)"')):
        a,p,t=row['actorId']['value'],row['entityId'],row['tick']
        if p not in plants:
            continue
        if row['type']=='EnterprisePolicySet':
            assigned[p].append((t,orders[row['commandId']]))
        elif row['type']=='MaintenanceDue':
            active[a,p]=t
        else:
            episodes.append((active.pop((a,p)),t,a,p))
    episodes.extend((t,10000,a,p) for (a,p),t in active.items())
    assert set(calls)=={(t,a,p) for start,end,a,p in episodes for t in range(start,end)}
    for start,end,a,p in sorted(episodes):
        hits=[t for t in range(start,end) if (t,a,p) in due]
        print('Эпизод',a,p,start,end,'оценки',len(hits),hits[:4])
    assert values and all(due[k][0]=='value' for k in values)
    assert all(calls[k]=='False' for k in supply)
    assert set(values)=={k for k,x in due.items() if x[0]=='value'}
    skipped=Counter()
    for k in sorted(supply):
        t,a,p=k
        m=next((x for tick,x in reversed(assigned[p]) if tick<=t),None)
        if not m or m['paused'] or not m['maintenance'] or not m['capital']:
            assert k not in due
            skipped['нет поручения' if not m else 'пауза' if m['paused'] else
                    'без ТО' if not m['maintenance'] else 'без импорта']+=1
        else:
            assert k in due
            if k in values:
                assert m['ceilingMinor']==values[k][4]
    print('Не вызван разбор цены',skipped)


def inspect(traced):
    calls={}
    supply=set()
    stops={}
    values={}
    with (traced/'log').open() as f:
        for text in f:
            if not text.startswith(('#T ','#G ','#S ','#V ')):
                continue
            tag,t,a,p,*x=text.split()
            key=int(t),int(a),int(p)
            if tag=='#T':
                assert key not in calls
                calls[key]=x[0]
            elif tag=='#G':
                assert key in calls and key not in supply
                supply.add(key)
            elif tag=='#V':
                item,*numbers=x
                values[key]=[item,*map(int,numbers)]
            else:
                assert key not in stops and (key in supply)==(int(x[1])>0)
                stops[key]=x
    due={k:v for k,v in stops.items() if k in supply}
    print('Вызовов при долге',len(calls),Counter(calls.values()),'дошли до расходников',len(supply),
          'оценок',len(stops),'при долге',len(due))
    print('При долге',Counter(x[0] for x in due.values()))
    print('Из них без продаж',sum(x[0]=='unsold' and x[2]=='0' for x in due.values()))
    print('Без долга',Counter(x[0] for k,x in stops.items() if k not in supply))
    print('Деталь',Counter(x[5] if len(x)>5 else '-' for x in due.values()))
    for a in sorted({k[1] for k in calls}):
        rows=[k for k in due if k[1]==a]
        print('Владелец',a,'тиков',sum(k[1]==a for k in calls),'первая проверка',min(rows,default=None),
              'оценок',len(rows),Counter(due[k][0] for k in rows))
    if values:
        print('Первая смета',min(values),values[min(values)])
        print('Первая положительная',next(((k,v) for k,v in values.items() if v[2]>0),None))
        print('Положительные по владельцам',Counter(k[1] for k,v in values.items() if v[2]>0))
        print('Количество в сметах',Counter((v[0],v[1]) for v in values.values()))
        print('Лимиты',Counter((v[0],v[4]) for v in values.values()))
        key=max(values,key=lambda k:values[k][2])
        print('Наибольший эффект',key,values[key])
        key=max(values,key=lambda k:values[k][2]/values[k][1])
        print('Максимум за деталь',key,values[key])
        rules=json.loads((traced/'run/scenario.json').read_text())['economy']['industry']
        causes=Counter()
        for item,q,loss,funds,limit,margin,active,cycle,condition in values.values():
            # Износ растёт, ремонт уменьшает его. До последнего тика
            # достаточно проверить, разделяет ли их хотя бы один порог.
            low=10000-condition-(active-1)*10000//rules['repairTicks']
            high=10000-condition+(active-1)*10000//rules['wearTicks']
            if margin<=0:
                reason='нет маржи'
            elif active<cycle:
                reason='меньше цикла'
            elif not any(low<x<=high for x in (1000,2500,5000,7500,9000)):
                assert loss==0
                reason='одинаковые ступени'
            elif loss==0:
                reason='округление'
            else:
                reason='до лимита' if loss<=limit*q else 'выше лимита'
            causes[item,reason]+=1
        print('Сметы',causes,'деньги до лимита включительно',
              sum(v[3]<=v[4]*v[1] for v in values.values()))
    return calls,supply,due,values


if __name__=='__main__':
    if not __debug__:
        raise RuntimeError('Для сверки необходимы проверки Python. Запустите без -O.')
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('dest',type=Path,help='Новый подкаталог artifacts для изолированного прогона')
    parser.add_argument('--runner',type=Path,help='Каталог готовых Release DLL. Без него только сверка')
    parser.add_argument('--control',type=Path,default=Path('artifacts/e18/control'))
    parser.add_argument('--reference',type=Path,default=Path('artifacts/e18/service42'))
    args=parser.parse_args()
    if args.runner:
        prepare(args.dest,args.runner)
        subprocess.run([sys.executable,HERE/'run.py',args.dest/'check','--dll',args.dest/'bin/Research.Runner.dll',
                        '--ticks','10000','--economy','23-service','--journal','strategic'],check=True)
    report(args.dest,args.control,args.reference)
