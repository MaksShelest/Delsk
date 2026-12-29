"""Проверки локальных профилей V18–V20. Планы фиксируют разрешённые параметры без ключей."""
import json
import math
import re
import subprocess
from urllib.parse import urlsplit

from research_executors import address
from research_catalog import HYBRIDS, STRATEGY_GENERATIONS

CREDENTIAL = re.compile(r'authorization|bearer\s+|api[-_ ]?key|password|secret|\bsk-[a-zA-Z0-9_-]{12,}|://[^/\s]+@',re.I)


def bounded(value, lo, hi):
    return type(value) is int and lo <= value <= hi


def validate_profile(profile):
    fields = {'api','contextBytes','timeoutMilliseconds','parallelism','devices'}
    if not isinstance(profile,dict) or set(profile)-fields:
        raise ValueError('Неизвестный параметр локального профиля')
    api = profile.get('api')
    if not isinstance(api,dict) or set(api)-{'endpoint','model','maximumOutputTokens','seed','temperature','responseFormat'}:
        raise ValueError('Локальный профиль принимает только адрес и параметры генерации')
    endpoint = api.get('endpoint')
    model = api.get('model')
    temp = api.get('temperature',0)
    if (not isinstance(endpoint,str) or not endpoint.isascii() or not endpoint.isprintable()
            or len(endpoint)>100 or not isinstance(model,str) or not model.isprintable()
            or not model.strip() or len(model)>120 or CREDENTIAL.search(model)):
        raise ValueError('Укажите локальный адрес и идентификатор модели')
    address(endpoint)
    if (not bounded(api.get('maximumOutputTokens',512),16,4096)
            or api.get('seed') is not None and not bounded(api['seed'],0,2147483647)
            or type(temp) not in (int,float) or not math.isfinite(temp) or not 0<=temp<=2
            or api.get('responseFormat','json-schema') not in ('json-object','json-schema','prompt')
            or not bounded(profile.get('timeoutMilliseconds'),100,120000)
            or not bounded(profile.get('contextBytes'),1024,65536)
            or not bounded(profile.get('parallelism'),1,8)):
        raise ValueError('Проверьте контекст, лимит ответа, таймаут, seed, температуру и число слотов')
    devices = profile.get('devices',[])
    if not isinstance(devices,list) or len(devices)>16 or any(
            not isinstance(uid,str) or len(uid)>80 or not uid.startswith('GPU-') for uid in devices):
        raise ValueError('Ожидается список UUID локальных GPU')
    return profile


def validate_strategy(plan):
    data = plan.get('modelData')
    if not isinstance(data,dict) or 'strategy' not in data:
        if plan.get('strategyPair') is not None:
            raise ValueError('Парный контроль требует стратегию V18, V19 или V20')
        return False
    cfg = data['strategy']
    if (set(data)!={'strategy'} or not isinstance(cfg,dict)
            or set(cfg)!={'version','timing','onError','intervalTicks','ttlTicks','actors'}
            or cfg['version']!='v18-choice-1' or cfg['timing'] not in ('strict','async')
            or cfg['onError'] not in ('stop','continue') or plan.get('mode')!='hybrid'
            or 'modelStudy' in plan or 'modelTiming' in plan or plan.get('modelProvider')!='openai'
            or not bounded(cfg['intervalTicks'],1,100000) or not bounded(cfg['ttlTicks'],1,100000)
            or not isinstance(cfg['actors'],dict) or not 1<=len(cfg['actors'])<=11
            or not isinstance(plan.get('generations'),dict) or 'ordinaryNpcCount' not in plan
            or type(plan.get('strategyPair',False)) is not bool
            or plan.get('strategyPair') and (plan.get('factors') or 'design' in plan)):
        raise ValueError('Неверный протокол v18-choice-1 или несовместимые факторы')
    ports = {}
    for actor,binding in cfg['actors'].items():
        generation = plan['generations'].get(actor)
        if (generation not in STRATEGY_GENERATIONS or generation not in HYBRIDS or not isinstance(binding,dict)
                or binding.get('role') not in ('consultant','strategy')
                or cfg['timing']=='async' and binding['role']!='consultant'
                or not isinstance(binding.get('profile'),str) or not 1<=len(binding['profile'])<=64
                or not binding['profile'].isprintable() or CREDENTIAL.search(binding['profile']) or 'devices' in binding):
            raise ValueError('Для каждого нейросетевого участника выберите V18, V19 или V20 и совместимую роль')
        validate_profile({k:v for k,v in binding.items() if k not in ('role','profile')})
        port = address(binding['api']['endpoint'])[1]
        if ports.setdefault(port,binding['parallelism']) != binding['parallelism']:
            raise ValueError('У профилей с общим портом должно совпадать число слотов')
    return True


def choose(profiles, gpus, usage=None):
    """Ранжирование только явно разрешённых профилей с заявленной владельцем привязкой."""
    by_id = {g['uuid']:g for g in gpus}
    def score(p):
        cfg = validate_profile(p['value'])
        key = address(cfg['api']['endpoint'])
        busy = (usage or {}).get(key,0)/cfg['parallelism']
        devices = [by_id.get(uid) for uid in cfg.get('devices',[])]
        if not devices or any(not g or g.get('utilization') is None or g.get('freeMiB') is None for g in devices):
            return busy,1,0,0,p['id']
        # У распределённой модели важна самая загруженная карта, а не сумма памяти.
        return busy,0,max(g['utilization'] for g in devices),-min(g['freeMiB'] for g in devices),p['id']
    if not profiles:
        raise ValueError('Нет локальных профилей')
    return min(profiles,key=score)


def probe(profile):
    from research_lab_launch import RUNNER
    from research_workspace import model_tags
    validate_profile(profile)
    api = profile['api']
    url = urlsplit(api['endpoint'])
    result = dict(listed=None,generated=False)
    try:
        models = model_tags(f'{url.scheme}://{url.netloc}/','openai')['models']
        result.update(listed=api['model'] in [m['name'] for m in models])
    except (OSError,ValueError,TypeError,KeyError):
        pass
    payload = dict(profile='probe',role='strategy',**{k:v for k,v in profile.items() if k!='devices'})
    child = subprocess.run(['dotnet',str(RUNNER),'--probe-v18'],input=json.dumps(payload),
        timeout=profile['timeoutMilliseconds']/1000+15,capture_output=True,encoding='utf-8')
    if child.returncode:
        raise ValueError('Не удалась проверка через Runner. Проверьте адрес и сборку лаборатории.')
    return result | json.loads(child.stdout)
