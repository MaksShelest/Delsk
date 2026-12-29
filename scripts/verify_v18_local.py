"""Локальная проверка генерации, телеметрии и исполнения V18 в Research.Runner."""
import argparse
import json
from pathlib import Path
import sys
import threading
import time
from urllib.parse import urlsplit
import uuid

from research_lab import Lab, read, write
from research_lab_launch import ROOT, configure_text_io, prepare
from research_resources import nvidia
from research_strategy import address, probe, validate_profile
from research_workspace import model_tags


def profile(endpoint, model=None, response='json-schema'):
    endpoint = endpoint.strip().rstrip('/')+'/'
    address(endpoint)
    if not model:
        url = urlsplit(endpoint)
        try:
            models = model_tags(f'{url.scheme}://{url.netloc}/','openai')['models']
            for row in models:
                name = row['name']
                if isinstance(name,str) and name.isprintable() and len(name)<=120:
                    print(' •',name)
        except (OSError,ValueError,TypeError,KeyError):
            print('Список моделей недоступен. Можно проверить генерацию по ID.')
        model = input('Введите ID загруженной модели > ').strip()
    return validate_profile(dict(
        api=dict(endpoint=endpoint,model=model,temperature=0,seed=42,maximumOutputTokens=512,responseFormat=response),
        contextBytes=16384,parallelism=1,timeoutMilliseconds=120000))


def trial(profiles, ticks=450):
    plan=read(ROOT/'docs/research/e6-16/lab.json')
    plan.pop('checkpointInterval')
    actors={str(actor):dict(p,role='strategy',profile='local-'+str(i+1))
            for i,(actor,p) in enumerate(zip((4,10),profiles))}
    cfg=dict(version='v18-choice-1',timing='strict',onError='stop',intervalTicks=500,ttlTicks=300,actors=actors)
    return plan|dict(id='city-economy',ticks=ticks,title='E6.17 · Проверка V18',mode='hybrid',
                     modelProvider='openai',modelData=dict(strategy=cfg))


def verification(folder, profiles, simulated=False):
    report=dict(simulated=simulated,source='local OpenAI-compatible API',probes=[],samples=[],
                hybrid='not started',evidence=None,devices=[])
    stop=threading.Event()
    def sample(phase):
        report['samples'].append(dict(phase=phase,seconds=time.time(),gpus=nvidia()))
    def monitor():
        while not stop.is_set():
            sample(report['hybrid'] if report['hybrid']=='running' else 'probe')
            if stop.wait(2):
                break
    def save():
        write(folder/'report.json',report)
    sample('before')
    worker=threading.Thread(target=monitor,daemon=True)
    worker.start()
    try:
        for p in profiles:
            response=probe(p)
            timing=response.get('serverTiming') or {}
            ms=timing.get('generationMilliseconds')
            if ms and response.get('completionTokens'):
                response['tokensPerSecond']=round(response['completionTokens']*1000/ms,2)
            report['probes'].append(response)
            print(p['api']['model'],json.dumps(response,ensure_ascii=False))
            if not response['valid']:
                raise ValueError('Модель не вернула допустимое решение. Проверьте ID и --format.')
        lab=Lab(folder,interactive=True)
        key=lab.enqueue(trial(profiles))
        report.update(series=key,hybrid='running')
        print('Запущены 11 V18, seed 42, 450 тиков, строгое ожидание без fallback.')
        lab.start()
        lab.thread.join()
        job=lab.series[-1]['jobs'][0]
        report['hybrid']=job['status']
        out=folder/key/'runs'/job['id']/str(job['attempt'])
        if (out/'strategy-summary.json').is_file():
            report.update(decisions=read(out/'strategy-summary.json'))
            report['evidence']=report['decisions']['evidence']
            for a in report['decisions']['actors']:
                print(f"№{a['actorId']} · {a['model']} · запросов {a['sent']}, принято движком {a['applied']}, "
                      f"изменили выбор {a['changed']}, fallback {a['fallback']}")
        if job['status']!='succeeded' or report['evidence']!='Applied':
            raise ValueError('Исполнение для всех моделей не подтверждено. Проверьте отчёт и журнал попытки.')
        report['worldHash']=read(out/'summary.json')['stateHash']
    finally:
        stop.set()
        worker.join()
        sample('after')
        devices={}
        for s in report['samples']:
            for card in s['gpus']:
                d=devices.setdefault(card['uuid'],dict(name=card['name'],uuid=card['uuid'],peakDuring=None))
                v=card.get('utilization')
                if s['phase'] in ('probe','running') and v is not None:
                    d['peakDuring']=max(d['peakDuring'] or 0,v)
        report['devices']=list(devices.values())
        for d in devices.values():
            peak=d['peakDuring']
            print(d['name'],d['uuid'],'· пик во время теста',str(peak)+'%' if peak is not None else 'нет замера')
        print('Активность карты не доказывает размещение модели на ней.' if devices else 'Нет телеметрии NVIDIA.')
        save()
        print('Отчёт',folder/'report.json')
    return report


def main():
    configure_text_io()
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--endpoint')
    parser.add_argument('--model')
    parser.add_argument('--second-endpoint')
    parser.add_argument('--second-model')
    parser.add_argument('--format',choices=('json-schema','json-object','prompt'),default='json-schema')
    parser.add_argument('--simulated',action='store_true',help='Явно пометить проверку с имитатором')
    parser.add_argument('--output',type=Path,default=ROOT/'artifacts'/'v18-local')
    args=parser.parse_args()
    root=args.output.resolve()
    folder=root/uuid.uuid4().hex[:10]
    folder.mkdir(parents=True)
    endpoint=args.endpoint or input('Полный локальный URL Basalt с портом, без ключей > ')
    profiles=[profile(endpoint,args.model,args.format)]
    second=args.second_endpoint
    if not args.endpoint and not second:
        second=input('URL второго API, для одного сервера нажмите Enter > ').strip()
    if second or args.second_model:
        profiles.append(profile(second or endpoint,args.second_model,args.format))
    prepare(folder)
    verification(folder,profiles,args.simulated)
    print('Проверено на имитаторе.' if args.simulated else 'Структурированный ответ API и команда в мире подтверждены.')


if __name__=='__main__':
    try:
        main()
    except (ValueError,OSError,EOFError) as error:
        print(str(error),file=sys.stderr)
        sys.exit(1)
