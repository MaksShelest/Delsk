"""Локальная политика. Никаких изменений affinity или параметров мира."""
import ctypes
import hashlib
import json
import os
import platform
import shutil
import subprocess
import threading
import time
from contextlib import contextmanager
from pathlib import Path

MIB = 1024**2
DEFAULT = dict(mode='auto', worlds=1, workers=1, cpu=1, memoryMiB=4096,
               modelCpu=1, queue=8, endpoints=[], pins={}, sticky=True)


def cgroup_available(base, limit, current, host_available):
    """После экспорта memory.current включает и обратимо занятый файловый кэш."""
    clean=0
    try:
        lines=(base/'memory.stat').read_text().splitlines()
        stats={k:int(v) for k,v in (line.split() for line in lines)}
        # Не рассчитываем на активные страницы, отображения, несброшенные
        # записи или разделяемую память. При неполной статистике берём только остаток.
        reserved=sum(stats[k] for k in ('file_mapped','file_dirty','file_writeback','shmem','unevictable'))
        if min(stats.values())>=0:
            clean=max(0,min(current,stats['file'],stats['inactive_file'])-reserved)
    except (OSError,ValueError,KeyError):
        pass
    return min(host_available,max(0,limit-current+clean))


def memory():
    total = available = limit = None
    try:
        if os.name == 'nt':
            status = (ctypes.c_ulonglong*8)()
            status[0] = 64
            if ctypes.windll.kernel32.GlobalMemoryStatusEx(status):
                total, available = status[1:3]
        elif Path('/proc/meminfo').exists():
            fields = {line.split(':')[0]: int(line.split()[1])*1024 for line in Path('/proc/meminfo').read_text().splitlines()}
            total, available = fields.get('MemTotal'), fields.get('MemAvailable')
            base = Path('/sys/fs/cgroup')
            if (base/'memory.max').is_file() and (base/'memory.max').read_text().strip().isdigit():
                limit = int((base/'memory.max').read_text())
                available = cgroup_available(base,limit,int((base/'memory.current').read_text()),available)
    except (OSError, ValueError, AttributeError, TypeError):
        pass
    return {k: v//MIB if v is not None else None for k,v in
            [('totalMiB',total),('availableMiB',available),('limitMiB',limit)]}


def windows_cores():
    # RelationProcessorCore, группы процессоров перечислены после первых 32 байт.
    fn = ctypes.windll.kernel32.GetLogicalProcessorInformationEx
    n = ctypes.c_uint()
    fn(0, None, ctypes.byref(n))
    buf = ctypes.create_string_buffer(n.value)
    if not fn(0,buf,ctypes.byref(n)):
        return None,None
    pos,classes = 0,{}
    while pos+32 <= n.value:
        size = int.from_bytes(buf.raw[pos+4:pos+8],'little')
        if size<32 or pos+size>n.value:
            return None,None
        key = str(buf.raw[pos+9])
        classes[key] = classes.get(key,0)+1
        pos+=size
    return sum(classes.values()) or None,classes or None


def smi_tool():
    exe = shutil.which('nvidia-smi')
    if not exe and os.name=='nt':
        for path in (Path(os.environ.get('SystemRoot','C:/Windows'))/'System32/nvidia-smi.exe',
                     Path(os.environ.get('ProgramFiles','C:/Program Files'))/'NVIDIA Corporation/NVSMI/nvidia-smi.exe'):
            if path.is_file():
                return str(path)
    return exe


def nvidia():
    import csv
    exe = smi_tool()
    if not exe:
        return []
    def query(kind, fields):
        try:
            result = subprocess.run([exe,'--query-'+kind+'='+fields,'--format=csv,noheader,nounits'],
                capture_output=True,timeout=3,encoding='utf-8',errors='replace',check=True,
                creationflags=getattr(subprocess,'CREATE_NO_WINDOW',0))
            return list(csv.reader(result.stdout.splitlines(),skipinitialspace=True))
        except (OSError,ValueError,csv.Error,subprocess.SubprocessError):
            return None

    def number(field):
        try:
            return float(field) if '.' in field else int(field)
        except ValueError:
            return None

    fields = 'uuid,name,memory.total,memory.free,utilization.gpu'
    devices = query('gpu',fields+',memory.used,temperature.gpu,power.draw') or query('gpu',fields)
    if not devices:
        return []
    processes = query('compute-apps','gpu_uuid,pid,process_name,used_memory')
    rows = []
    stamp=time.time()
    for data in devices:
        if len(data) not in (5,8):
            continue
        uid,name,*nums = [x.strip() for x in data]
        if not uid.startswith('GPU-'):
            continue
        info = dict.fromkeys(('totalMiB','freeMiB','utilization','usedMiB','temperatureC','powerW'))
        info.update(zip(info,map(number,nums)))
        apps = None if processes is None else [
            dict(pid=number(p[1]),name=p[2].replace('\\','/').split('/')[-1][:100],usedMiB=number(p[3]))
            for p in processes if len(p)==4 and p[0].strip()==uid][:32]
        rows.append(dict(uuid=uid,name=name,**info,processes=apps,sampledAt=stamp))
    return sorted(rows,key=lambda x:x['uuid'])


def hardware():
    logical=os.cpu_count() or 1
    affinity=quota=physical=classes=None
    name=platform.processor() or None
    try:
        if hasattr(os,'sched_getaffinity'):
            allowed=os.sched_getaffinity(0)
            affinity=len(allowed)
            if Path('/proc/cpuinfo').exists():
                name=next((x.split(':',1)[1].strip() for x in Path('/proc/cpuinfo').read_text().splitlines()
                           if x.startswith('model name')),name)
            file=Path('/sys/fs/cgroup/cpu.max')
            if file.exists():
                budget,period=file.read_text().split()
                if budget!='max':
                    quota=int(budget)/int(period)
            topology=[Path(f'/sys/devices/system/cpu/cpu{i}/topology') for i in allowed]
            physical=len({((p/'physical_package_id').read_text(),(p/'core_id').read_text()) for p in topology})
        elif os.name=='nt':
            import winreg
            try:
                with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE,r'HARDWARE\DESCRIPTION\System\CentralProcessor\0') as cpu:
                    name=winreg.QueryValueEx(cpu,'ProcessorNameString')[0].strip()
            except OSError:
                pass
            api=ctypes.windll.kernel32
            # Жёсткая доля CPU объекта Job. Вес очереди не является квотой.
            rate=(ctypes.c_uint32*2)()
            if api.QueryInformationJobObject(None,15,ctypes.byref(rate),8,None):
                if rate[0]&5==5 and 0<rate[1]<=10000:
                    quota=logical*rate[1]/10000
            mask,system=ctypes.c_size_t(),ctypes.c_size_t()
            if api.GetProcessAffinityMask(api.GetCurrentProcess(),ctypes.byref(mask),ctypes.byref(system)) and mask.value:
                affinity=mask.value.bit_count()
            physical,classes=windows_cores()
    except (ValueError, OSError, AttributeError):
        pass
    usable=max(1,min(logical,affinity or logical,int(quota) if quota is not None else logical))
    data=dict(os=platform.system(),arch=platform.machine(),name=name,logical=logical,affinity=affinity,
              quota=quota,availableCpu=usable,physical=physical,efficiency=classes,gpus=nvidia(),**memory())
    identity={k:v for k,v in data.items() if k not in ('availableMiB','gpus')}
    identity.update(node=platform.node(),gpu=sorted(g['uuid'] for g in data['gpus']))
    data['machine']=hashlib.sha256(json.dumps(identity,sort_keys=True).encode()).hexdigest()
    return data


def validate(raw):
    if not isinstance(raw,dict) or set(raw)-set(DEFAULT):
        raise ValueError('Неизвестный параметр ресурсов')
    policy=DEFAULT|raw
    if policy['mode'] not in ('auto','background','max','manual'):
        raise ValueError('Неизвестный режим')
    for key,lo,hi in [('cpu',1,256),('workers',1,256),('worlds',1,32),('memoryMiB',256,1048576),
                      ('queue',1,512),('modelCpu',1,128)]:
        if type(policy[key]) is not int or not lo<=policy[key]<=hi:
            raise ValueError(f'{key} вне диапазона {lo}–{hi}')
    from research_executors import validate as validate_endpoints
    validate_endpoints(policy)
    return policy


def signature(plan):
    fields=('scenario','economy','economyData','mode','recording','ordinaryNpcCount','ordinaryDifficulty',
            'researchMode','recordWorld','checkpointInterval','inspectionInterval','ticks','design','factors','electionPolicy',
            'startingIndustry','modelProvider','modelTiming','candidateTrace','decisionJournal')
    data=json.dumps({k:plan.get(k) for k in fields},sort_keys=True,separators=(',',':'))
    return hashlib.sha256(data.encode()).hexdigest()


def calibration_for(profile,plan):
    if not profile or not plan or profile.get('plan')==signature(plan):
        return profile
    # Ранняя стандартная проба даёт только оценку конкурентности для короткой серии.
    if not profile.get('late') and not profile.get('plan') and plan.get('ticks',0)<=1000:
        return dict(worlds=profile['worlds'],workers=1)
    return None


def model_limit(profile,policy):
    if profile and profile.get('modelEndpoints')==policy['endpoints']:
        return profile.get('modelLimit',1)
    return 1


def limits(hw, policy, calibrated=None, count=None):
    mode=policy['mode']
    cap=hw['availableCpu']
    physical=min(cap,hw['physical'] or min(2,cap))
    memory_cap=hw['limitMiB'] or hw['totalMiB']
    mem=max(256,int((memory_cap or 4096)*.8))
    if mode=='manual':
        cpu=min(cap,policy['cpu'])
        mem=min(mem,policy['memoryMiB'])
        worlds,workers=policy['worlds'],min(4,policy['workers'])
    elif mode=='max':
        cpu=physical
        worlds,workers=cpu,1
    elif mode=='auto':
        # Резерв ОС, а на гибридных CPU — также часть младшего класса ядер.
        classes=hw.get('efficiency') or {}
        small=classes[min(classes,key=int)] if len(classes)>1 else 0
        cpu=max(1,physical-1-min(small//2,physical//3))
        worlds,workers=cpu,1
        if calibrated:
            if count == 1:
                worlds,workers=1,calibrated.get('singleWorkers',1)
            else:
                worlds,workers=calibrated['worlds'],calibrated['workers']
    else:
        cpu,worlds,workers=1,1,1
    managed=sum(e.get('slots',1) for e in policy['endpoints'] if e.get('managed'))
    reserved=managed*policy['modelCpu']
    if mode!='manual':
        cpu=min(cap,max(cpu,reserved+1))
    if reserved>=cpu:
        return dict(cpu=cpu,modelCpu=reserved,worlds=0,workers=0,memoryMiB=mem)
    workers=max(w for w in (1,2,4) if w<=min(cpu-reserved,workers))
    if count is not None:
        worlds=min(worlds,max(1,count))
    return dict(cpu=cpu,modelCpu=reserved,worlds=min(worlds,(cpu-reserved)//workers,32),
                workers=workers,memoryMiB=mem)


def estimate(job):
    # Включает пиковое сосуществование старой истории и нового экспорта.
    # При 7 участниках и 15 000 тиках на машине владельца наблюдался пик 4923 МиБ.
    actors=job.get('ordinaryNpcCount',3)+1
    per_tick=(.48 if job.get('recordWorld') else .32)*max(1,actors/7)
    # Индексированная история 11 V18. Измерено 12,5 ГиБ при t70000 на Windows.
    # Добавляем четверть на разброс. Оценка по старой истории остаётся видимой.
    if job.get('indexedHistory') and not job.get('recordWorld') and actors==11 and (
            job.get('economy')=='real-economy-v1-21' and len(job.get('generations') or {})==11 and
            set(job['generations'].values())=={'V18'}):
        per_tick=12800/70000*1.25
    return max(768,512+int(job.get('ticks',1000)*per_tick))


def admission(hw,policy,active,job,calibrated=None,*,plan=None,count=None):
    slots=model_limit(calibrated,policy)
    calibrated=calibration_for(calibrated,plan)
    cap=limits(hw,policy,calibrated,count)
    if (count == 1 and job.get('indexedHistory') and not calibrated and policy['mode'] in ('max','auto')
            and cap['cpu']-cap['modelCpu'] >= 2):
        cap.update(workers=2,worlds=1)
    if plan and 'ordinaryNpcCount' in plan:
        job=dict(job,ordinaryNpcCount=plan['ordinaryNpcCount'],economy=plan.get('economy'),generations=plan.get('generations'))
    if active and policy['mode']=='auto' and (hw.get('systemCpu') or 0)>90:
        return None,'Высокая загрузка CPU. Ожидание свободных ресурсов'
    request=estimate(job)
    if job.get('mode')=='hybrid' and policy['mode']=='auto':
        cap['worlds']=min(cap['worlds'],slots)
    if calibrated:
        request=max(request,int(calibrated.get('peakPerWorld',0)))
    if policy['mode']=='manual' and request>cap['memoryMiB']:
        return None,f'Для этого мира оценка {request} МиБ превышает ручной бюджет'
    if not cap['worlds']:
        return None,'Недостаточно CPU после резерва модели'
    if len(active)>=cap['worlds'] or sum(a['workers'] for a in active)+cap['workers']+cap['modelCpu']>cap['cpu']:
        return None,'Заняты работники'
    available=memory()['availableMiB']
    if available is not None and available<min(request+384,1024):
        return None,'Мало свободной памяти'
    # Оценка не запрещает один длинный опыт, но исключает второй при нехватке запаса.
    if active and (available is None or sum(max(a['estimateMiB'],a.get('peakMiB',0)) for a in active)+request>
                   cap['memoryMiB'] or available<request+512):
        return None,'Ожидание памяти для контрольной точки и экспорта'
    return cap|dict(estimateMiB=request),None


def progress(out):
    try:
        v=json.loads((out/'run-progress.json').read_text(encoding='utf-8-sig'))
        return {k:v.get(k) for k in ('tick','activeSeconds','pauseSeconds','modelWaitSeconds','exportMilliseconds',
            'workingSetBytes','peakWorkingSetBytes','cpuSeconds','cpuLoad','allocatedBytes','phases','decisions',
            'workerLimit','parallelChecks','checkpointTick','heartbeatAt','simulationSeconds','elapsedSeconds',
            'scale','gc','checkpointMs','checkpointBytes','dataBytes','pipelineHashes','indexedHistory','checkpointFault','serviceSeconds','checkpointSeconds','exportSeconds','ticksPerSecond','cpuAverage','cpuPeak','checkpointWarning')}
    except (OSError,ValueError):
        return {}


def cpu_times():
    """Пара накопительных счётчиков ОС. Единицы сокращаются в отношении разностей."""
    try:
        if os.name == 'nt':
            idle,kernel,user = (ctypes.c_ulonglong() for _ in range(3))
            if ctypes.windll.kernel32.GetSystemTimes(ctypes.byref(idle),ctypes.byref(kernel),ctypes.byref(user)):
                return idle.value,kernel.value+user.value
        else:
            with open('/proc/stat',encoding='ascii') as source:
                values=list(map(int,source.readline().split()[1:9]))
            return values[3]+values[4],sum(values)
    except (OSError,ValueError,IndexError,AttributeError):
        pass
    return None


class Monitor:
    """Общая проба на лабораторию. Опрос драйвера никогда не блокирует очередь."""
    def __init__(self,hw):
        self.lock=threading.Lock()
        self.previous=cpu_times()
        self.system=None
        self.gpus=hw['gpus']
        self.last=self.last_gpu=time.monotonic()
        self.reading=False

    def _refresh(self):
        try:
            rows=nvidia()
            with self.lock:
                self.gpus=rows
        finally:
            with self.lock:
                self.reading=False

    def sample(self):
        with self.lock:
            now=time.monotonic()
            if now-self.last>=2:
                current=cpu_times()
                old=self.previous
                self.previous,self.last,self.system=current,now,None
                if current and old and current[1]>old[1]:
                    self.system=round(max(0,min(100,100*(1-(current[0]-old[0])/(current[1]-old[1])))),1)
            if not self.reading and now-self.last_gpu>=8 and smi_tool():
                self.last_gpu,self.reading=now,True
                threading.Thread(target=self._refresh,daemon=True).start()
            return dict(systemCpu=self.system,gpus=self.gpus)

    @contextmanager
    def track(self,summary):
        stop=threading.Event()
        def add(key,value):
            if value is None:return
            row=summary.setdefault(key,dict(samples=0,average=0,peak=0))
            row['samples']+=1
            row['average']+=(value-row['average'])/row['samples']
            row['peak']=max(row['peak'],value)
        seen={}
        started=time.time()
        def record():
            data=self.sample()
            add('systemCpu',data['systemCpu'])
            for gpu in data['gpus']:
                uid=gpu['uuid']
                stamp=gpu.get('sampledAt',0)
                if stamp<started or seen.get(uid)==stamp:continue
                seen[uid]=stamp
                for field in ('utilization','temperatureC','powerW'):
                    add(uid+'-'+field,gpu.get(field))
                add(uid+'-usedMiB',gpu.get('usedMiB'))
        def loop():
            while not stop.wait(4):record()
        thread=threading.Thread(target=loop,daemon=True)
        thread.start()
        try:
            yield
        finally:
            stop.set()
            thread.join()
            record()


def speed_history(path):
    # Только хвост штатной телеметрии. Повторы heartbeat на паузе не заполняют график.
    result=[]
    try:
        with path.open('rb') as f:
            f.seek(max(0,os.fstat(f.fileno()).st_size-256*1024))
            if f.tell():f.readline()
            for line in f:
                try:
                    row=json.loads(line)
                    phase=row.get('status')
                    if phase=='paused' and result and result[-1][2]==phase:continue
                    result.append([row['elapsedSeconds'],row.get('ticksPerSecond30') or row.get('ticksPerSecond'),phase])
                except (KeyError,ValueError,TypeError,AttributeError):continue
    except OSError:pass
    return result[-80:]


def preview(hw,policy,calibrated,plan,count):
    if (type(count) is not int or not 1<=count<=10000 or not isinstance(plan,dict)
            or type(plan.get('ticks')) is not int or not 1<=plan['ticks']<=1000000
            or type(plan.get('ordinaryNpcCount')) is not int or not 3<=plan['ordinaryNpcCount']<=10):
        raise ValueError('Проверьте длительность и состав исследования')
    probe=calibration_for(calibrated,plan)
    cap=limits(hw,policy,probe,count)
    job=plan|dict(recordWorld=plan.get('recording')=='detailed')
    legacy=estimate(job)
    job['indexedHistory'] = plan.get('recording') in ('normal','brief') and job['ticks'] >= 3000 and not plan.get('profile')
    request=max(estimate(job),int((probe or {}).get('peakPerWorld',0)))
    grant,reason=admission(hw,policy,[],job,calibrated,plan=plan,count=count)
    if grant:
        cap.update(workers=grant['workers'],worlds=grant['worlds'])
    possible=cap['memoryMiB']//request
    if hw.get('availableMiB') is not None:
        possible=min(possible,max(0,hw['availableMiB']-512)//request)
    cap['worlds']=0 if reason else min(cap['worlds'],max(1,possible))
    if policy['mode']=='auto' and plan.get('mode')=='hybrid':
        cap['worlds']=min(cap['worlds'],model_limit(calibrated,policy))
    return cap|dict(estimateMiB=request,legacyMiB=legacy,extrapolated=job['ticks']>70000,wait=reason)
