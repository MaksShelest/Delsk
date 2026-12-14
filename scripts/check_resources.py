"""Локальная аппаратная приёмка. Каталог исследования всегда новый и изолированный."""
import argparse
import json
from pathlib import Path
import threading
import time
import zipfile
from research_calibration import measure
from research_lab import Lab, read, write
from research_resources import hardware
from research_lab_launch import git_dirty, git_head, lock_queue, configure_text_io


def experiment(folder,policy,plan):
    # Отдельная одноразовая рабочая область, один владелец, без доступа к основной очереди.
    lab=Lab(folder)
    if 'machine' in policy:
        if policy['machine']!=lab.hardware['machine']:
            raise ValueError('Этот файл настроек относится к другому компьютеру')
        policy=policy['policy']
    lab.configure(policy)
    key=lab.enqueue(plan)
    start=time.monotonic()
    lab.start()
    try:
        thread=lab.thread
        if thread:
            thread.join()
    except KeyboardInterrupt:
        lab.request_stop()
        raise
    outputs=[]
    for j in lab.series[0]['jobs']:
        path=folder/key/'runs'/j['id']/str(j['attempt'])
        resource=path/'resources.json'
        outputs.append(dict(job=j['id'],status=j['status'],error=j.get('error') or lab.wait_reason,
            passport=read(resource) if resource.exists() else None))
    return dict(seconds=time.monotonic()-start,worlds=outputs)


def main():
    configure_text_io()
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--late',type=Path,help='Алгоритмическая точка от 10 000 тиков')
    parser.add_argument('--resources',type=Path,help='resources.local.json из лаборатории')
    parser.add_argument('--plan',type=Path,help='План для отдельного полного запуска, в том числе с моделью')
    parser.add_argument('--game',type=Path,help='Измерения клиента performance.json')
    args=parser.parse_args()
    if args.resources and not args.plan:
        parser.error('Для проверки исполнителей нужен --plan')
    root=args.output.resolve()
    root.mkdir(exist_ok=False,parents=True)
    result=dict(sha=None if git_dirty() else git_head(),errors=[])
    lines=['# Аппаратная проверка Delsk','',f'SHA — {result["sha"] or "не подтверждён"}','']
    if args.game:
        result['game']=read(args.game)
        lines+=['## Клиент','',json.dumps(result['game'],ensure_ascii=False),'']
    try:
        if not args.game or args.late or args.plan:
            hw=result['host']=hardware()
            lines+=['## Расчёт мира','',f'{hw["os"]} · {hw["name"]} · доступно CPU {hw["availableCpu"]}', '',
                    '| Старт | Миров | Лимит на мир | Тик, мс¹ | Сумма, тик/с | До выхода, с | Пик, МиБ² |',
                    '|---:|---:|---:|---:|---:|---:|---:|']
            trial=result['trial']=measure(hw,args.late,threading.Event(),print,seconds=300)
            for row in trial['rows']:
                latency=max(x['elapsed']*1000/x['ticks'] for x in row['runs'])
                lines.append(f"| {row['start']} | {row['worlds']} | {row['workers']} | {latency:.2f} | "
                             f"{row['rate']:.2f} | {row['seconds']:.2f} | {row['peakMiB']:.1f} |")
            lines+=['','¹ Самый медленный мир после прогрева. Короткие пробы без экспорта. '
                    '² Сумма пиков процессов, верхняя оценка.','']
            if not args.late:
                lines+=['Поздняя точка не предоставлена.','']
    except Exception as error:
        result['errors'].append(str(error))
    if args.plan:
        try:
            folder=root/'acceptance'
            folder.mkdir()
            owner=folder/'host.lock'
            with owner.open('a+b') as lock:
                lock_queue(owner,lock)
                run=result['series']=experiment(folder,read(args.resources) if args.resources else {},read(args.plan))
            lines+=['## Полная серия','',f"До завершения очереди и экспорта {run['seconds']:.2f} с.",'']
            for row in run['worlds']:
                passport=row['passport'] or {}
                pool=passport.get('executors',{})
                p=passport.get('progress',{})
                lines+=[f"### {row['job']} · {row['status']}",'',
                        f"Активное время {p.get('activeSeconds')} с · ожидание модели {p.get('modelWaitSeconds')} с · "
                        f"очередь {pool.get('queueMs')} мс · исполнение {pool.get('executionMs')} мс · "
                        f"экспорт {p.get('exportMilliseconds')} мс.",'',
                        json.dumps(p.get('decisions'),ensure_ascii=False),'']
                for e in pool.get('items',[]):
                    lines+=[f"{e['id']} · GPU {e.get('confirmed') or 'не подтверждена'} · "
                            f"{e.get('loaded')} · {e.get('error') or e.get('lastError') or '—'}",'']
                if row['status']!='succeeded':
                    result['errors'].append(row['error'] or row['status'])
        except Exception as error:
            result['errors'].append(str(error))
    lines+=['Пустое значение означает отсутствие измерения. Назначение GPU подтверждает только связка PID и UUID.',
            '',*result['errors']]
    write(root/'results.json',result)
    (root/'report.md').write_text('\n'.join(lines)+'\n',encoding='utf-8')
    with zipfile.ZipFile(root/'report.zip','x',zipfile.ZIP_DEFLATED) as z:
        for name in ['report.md','results.json']:
            z.write(root/name,name)
        for file in root.glob('acceptance/*/runs/*/*/executor-requests.jsonl'):
            z.write(file,file.relative_to(root))
    print(root/'report.zip')
    return int(bool(result['errors']))


if __name__=='__main__':
    raise SystemExit(main())
