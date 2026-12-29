"""Loopback-only, token protected UI for the research runner queue.
Author: Шелестов Максим Евгеньевич.
"""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from functools import lru_cache
import json
import re
from pathlib import Path
import secrets
import shutil
import tempfile
import subprocess
import uuid
import threading
import time
import zipfile
from urllib.parse import urlsplit, unquote, parse_qs
from research_lab import DEFAULT, FACTORS, ROOT, unique, write


def export_details(workspace, query, snap=None, failure=None):
    from research_analysis import SECRET, diagnostic
    details = snap.availability() if snap else dict(issues=[])
    if snap:
        details.update(directory=str(snap.root), tick=snap.tick, incomplete=getattr(snap, 'incomplete', None))
    if failure:
        details['issues'].insert(0, failure)
    if snap and not snap.live and snap.missing and not details['issues']:
        details['issues'].append(diagnostic('missing', FileNotFoundError(), snap.prefix+snap.missing[0]))
    if not details['issues']:
        return details

    def identifier(name):
        value = query.get(name, '')
        return value if re.fullmatch(r'[\w.-]{1,128}', value) and not SECRET.search(value) else None

    # Диагностика вне серии, без текстов исключений, параметров модели и тел запросов.
    record = dict(series=identifier('id'), job=identifier('job'), attempt=identifier('attempt'),
                  issues=details['issues'], missing=details.get('missing', []))
    folder = workspace/'diagnostics'
    try:
        if folder.resolve() != folder:
            raise OSError()
        folder.mkdir(exist_ok=True)
        path = folder/('export-'+uuid.uuid4().hex+'.json')
        with path.open('x', encoding='utf-8') as out:
            json.dump(record, out, ensure_ascii=False, indent=2)
        details['diagnosticFile'] = str(path)
    except (OSError, RuntimeError):
        details['diagnosticFile'] = None
    return details


@lru_cache(maxsize=2)
def default_industries(version, workspace):
    # Запрашиваем только неизменяемый профиль этой сборки. Черновики и
    # пользовательские профили сюда не попадают. Не запускаем Runner из HTTP.
    from research_catalog import opening_catalog
    from research_lab import economy_source, read
    from research_lab_presets import new_lab_plan
    try:
        world=read(economy_source(new_lab_plan(),workspace))['world']
    except (ValueError,OSError,subprocess.TimeoutExpired):
        world={}
    return opening_catalog(world)


def make_server(lab, port=8765, *, installed=False, client=None):
    from research_lab_launch import components, component_status, version_id, workspace_id
    from research_lab import PROFILE_CATALOG
    from research_lab_presets import CITY_MAPS, city_plan, new_lab_plan, ordered_profiles, previous_guides
    initial = components()
    version = version_id(initial)
    industries = default_industries(version, lab.workspace)
    # Одна вкладка получает один комплект интерфейса до смены процесса.
    assets = {'/'+name:(ROOT/'scripts'/name).read_bytes() for name in (
        'research_lab.html','research_lab.css','research_lab.js','research_lab_science.js',
        'research_lab_actor.js','research_lab_diary.js','research_lab_design.js','research_lab_automation.js',
        'research_lab_commerce.js','research_lab_eta.js','research_lab_policies.js','research_lab_strategy.js','research_lab_industries.js','research_lab_exports.js','research_lab_quick.js')}
    gate = threading.Lock()
    operations = 0
    next_client = dict(client or {})

    def busy():
        return bool(operations or lab.active or (lab.thread and lab.thread.is_alive())
                    or (lab.tuning or {}).get('running') or
                    any(j['status'] == 'running' for s in lab.series for j in s['jobs']))

    def status():
        value = component_status(lab.workspace, initial, installed, client, PROFILE_CATALOG)
        with gate:
            if next_client != (client or {}):
                value['current'] = False
                value['issues'].append('Запущена другая сборка игры. Обновите лабораторию.')
            value.update(busy=busy(), instance=instance, workspace=workspace)
        return value

    workspace = workspace_id(lab.workspace)
    token = secrets.token_urlsafe(32)
    instance = secrets.token_hex(16)
    stopping = threading.Event()
    exports = {}
    export_lock = threading.Lock()
    from research_exports import Exports
    class Handler(BaseHTTPRequestHandler):
        timeout = 30
        def log_message(self, *_):
            pass

        def send(self, code, body, content='application/json; charset=utf-8'):
            raw = body if isinstance(body, bytes) else json.dumps(body, ensure_ascii=False).encode('utf-8')
            self.send_response(code)
            self.send_header('Content-Type', content)
            self.send_header('Content-Length', str(len(raw)))
            self.send_header('Cache-Control', 'no-store')
            self.send_header('X-Content-Type-Options', 'nosniff')
            self.send_header('Content-Security-Policy', "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; connect-src 'self'")
            try:
                self.end_headers()
                self.wfile.write(raw)
            except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
                # Вкладка закрылась во время ответа. Второй HTTP-ответ уже невозможен.
                return

        def authorized(self):
            # Reject foreign origins and DNS rebinding as well as missing tokens.
            expected = f'127.0.0.1:{self.server.server_port}'
            return self.headers.get('Host') == expected and self.headers.get('Origin', 'http://'+expected) == 'http://'+expected and secrets.compare_digest(self.headers.get('X-Lab-Token', ''), token)

        def analysis(self, path, q):
            key = tuple(q.get(k) for k in ('id','job','attempt'))
            archive = path.endswith('.zip')
            with export_lock:
                if path == '/api/analysis/progress':
                    return self.send(200, dict(stage=exports.get(key)))
                if archive and key in exports:
                    return self.send(409, dict(error='Архив этой попытки уже формируется.'))
                if archive:
                    exports[key] = 'Подготовка данных'

            def progress(stage):
                nonlocal archive
                if archive:
                    with export_lock:
                        if stage is None:
                            exports.pop(key, None)
                            archive = False
                        else:
                            exports[key] = stage
            try:
                if path == '/api/analysis/status':
                    return self.build_analysis(path, q, progress)
                with jobs.analysis_slot:
                    return self.build_analysis(path, q, progress)
            finally:
                progress(None)

        def build_analysis(self, path, q, progress):
            from research_analysis import InvalidSelection, PackageError, capture, diagnostic
            snap = None
            stage = 'read'
            try:
                snap = capture(lab, q.get('id'), q.get('job'), q.get('attempt'))
                state = snap.availability()['dataState']
                if state in ('noDirectory', 'missing'):
                    reason = 'Каталог попытки отсутствует.' if state == 'noDirectory' else 'Нет исходных файлов попытки.'
                    details = export_details(lab.workspace, q, snap, diagnostic('missing', FileNotFoundError()))
                    return self.send(404, dict(error=reason, details=details))
                if path == '/api/analysis/status':
                    for name in ('manifest.json','resolved-settings.json','resources.json'):
                        snap.read(name)
                    return self.send(200, dict(details=export_details(lab.workspace, q, snap)))
                if path == '/api/analysis':
                    stage = 'report'
                    text = snap.markdown()
                    details = export_details(lab.workspace, q, snap)
                    if text is None:
                        return self.send(500, dict(error='Не удалось сформировать Markdown. Скачайте пакет данных.',
                                                   details=details))
                    return self.send(200, dict(info=snap.info, text=text, details=details))
                stage = 'package'
                with tempfile.TemporaryFile() as stream:
                    snap.export_progress = progress
                    if path == '/api/economy.zip':
                        from research_analysis import economic_package
                        length = economic_package(snap, stream, progress)
                    else:
                        length = snap.package(stream)
                    progress('Передача браузеру')
                    stream.seek(0)
                    details = export_details(lab.workspace, q, snap)
                    # Короткий заголовок для браузера. Все исключения есть в манифесте.
                    header = {k:details[k] for k in ('reportState','dataState','incomplete','tick','missing','diagnosticFile')
                              if k in details}
                    header['issues'] = details['issues'][:1]
                    self.send_response(200)
                    self.send_header('Content-Type', 'application/zip')
                    self.send_header('Cache-Control', 'no-store')
                    self.send_header('Content-Length', str(length))
                    self.send_header('X-Delsk-Export', json.dumps(header))
                    stage = 'transfer'
                    # Снимок уже сформирован. Следующая выгрузка не зависит от передачи этого файла.
                    progress(None)
                    self.end_headers()
                    shutil.copyfileobj(stream, self.wfile)
            except Exception as error:
                if isinstance(error, InvalidSelection):
                    stage = 'selection'
                elif isinstance(error, (ValueError, TypeError, KeyError)) and stage == 'read':
                    stage = 'format'
                name = error.args[0] if isinstance(error, PackageError) else None
                details = export_details(lab.workspace, q, snap, diagnostic(stage, error.__cause__ or error, name))
                if stage == 'transfer':
                    return
                reason = dict(selection='Проверьте серию, задание и номер попытки.',
                              format='Нарушен формат сохранённых метаданных.',
                              read='Ошибка чтения данных. Проверьте права на каталог попытки.',
                              report='Не удалось сформировать Markdown. Скачайте пакет данных.',
                              package='Не удалось собрать ZIP. Проверьте место на диске или скачайте отдельные файлы.')
                return self.send(400 if stage == 'selection' else 500, dict(error=reason[stage], details=details))

        def admit(self, operation):
            # Счётчик включает запись настроек, валидацию, архив и передачу последнего байта экспорта.
            nonlocal operations
            with gate:
                if stopping.is_set():
                    return self.send(409, {'error':'Сервер обновляется. Повторите после запуска.'})
                operations += 1
            try:
                return operation()
            finally:
                with gate:
                    operations -= 1

        def do_GET(self):
            if urlsplit(self.path).path in ('/', '/api/version', '/api/health', '/api/state', '/api/catalog'):
                return self.get_response()
            return self.admit(self.get_response)

        def transfer(self, q):
            count = 0
            started = time.time()
            ok = False
            material = q.get('material', 'zip')
            with jobs.lease(q) as path:
                with path.open('rb') as stream:
                    length = path.stat().st_size
                    self.send_response(200)
                    self.send_header('Content-Type', {'zip':'application/zip','md':'text/markdown; charset=utf-8',
                                                       'summary':'application/json'}[material])
                    self.send_header('Content-Length', str(length))
                    self.send_header('Cache-Control', 'no-store')
                    self.send_header('X-Content-Type-Options', 'nosniff')
                    try:
                        self.end_headers()
                        while chunk := stream.read(256 * 1024):
                            self.wfile.write(chunk)
                            count += len(chunk)
                        ok = count == length
                    except OSError:
                        self.close_connection = True
                    finally:
                        jobs.delivered(q['uid'], material, count, started, ok)

        def get_response(self):
            path = urlsplit(self.path).path
            if path == '/api/health':
                expected = f'127.0.0.1:{self.server.server_port}'
                if self.headers.get('Host') != expected or self.headers.get('Origin', 'http://'+expected) != 'http://'+expected:
                    return self.send(403, {'error':'Use the loopback URL'})
                return self.send(200, dict(application='Delsk Research Lab', instance=instance, version=version, workspace=workspace,
                    project=initial['project'], protocol=2, installed=installed,
                    client=(client or {}).get('build'), clientCatalog=(client or {}).get('catalog')))
            if path == '/':
                if self.headers.get('Host') != f'127.0.0.1:{self.server.server_port}':
                    return self.send(403, {'error':'Use the printed loopback URL'})
                html = assets['/research_lab.html'].decode().replace('__TOKEN__', token).replace('__INSTANCE__', instance)
                return self.send(200, html.encode('utf-8'), 'text/html; charset=utf-8')
            if path in ('/research_lab.css','/research_lab.js','/research_lab_science.js','/research_lab_actor.js','/research_lab_diary.js','/research_lab_design.js','/research_lab_automation.js',
                         '/research_lab_commerce.js','/research_lab_eta.js','/research_lab_policies.js','/research_lab_strategy.js','/research_lab_industries.js','/research_lab_exports.js','/research_lab_quick.js'):
                if self.headers.get('Host')!=f'127.0.0.1:{self.server.server_port}':return self.send(403,{'error':'Use loopback'})
                return self.send(200,assets[path],'text/css; charset=utf-8' if path.endswith('.css') else 'text/javascript; charset=utf-8')
            if not self.authorized():
                return self.send(403, {'error':'Local researcher token required'})
            try:
                q={k:v[0] for k,v in parse_qs(urlsplit(self.path).query).items()}
                if path == '/api/exports':
                    return self.send(200, jobs.status(q))
                if path == '/api/exports/file':
                    return self.transfer(q)
                if path == '/api/exports/diagnostic':
                    return self.send(200, jobs.diagnostic(q))
                if path == '/api/storage':
                    return self.send(200, jobs.storage())
                if path in ('/api/analysis', '/api/analysis.zip', '/api/economy.zip', '/api/analysis/progress', '/api/analysis/status'):
                    return self.analysis(path, q)
                if path=='/api/commerce':
                    from research_commerce import journal
                    return self.send(200,journal(lab,q))
                if path in ('/api/automation/world','/api/automation/log'):
                    from research_automation import world, journal
                    return self.send(200,(world if path.endswith('/world') else journal)(lab,q))
                if path=='/api/design':
                    from research_lab import read, economy_source, ORDINARY_PROFILES
                    from research_design import economy_fields, TEMPLATES
                    from research_lab_presets import INDUSTRIAL_PROFILE, LIVING_PROFILE, industrial_plans, living_plans
                    name = q.get('profile')
                    if name not in ORDINARY_PROFILES:
                        raise ValueError('Неизвестный профиль')
                    profile = read(economy_source(dict(economy=name, ordinaryNpcCount=3), lab.workspace))
                    plans = industrial_plans(profile) if name == INDUSTRIAL_PROFILE else []
                    guides = {}
                    if name in (LIVING_PROFILE, 'real-economy-v1-4', 'real-economy-v1-5', 'real-economy-v1-6','real-economy-v1-7','real-economy-v1-8','real-economy-v1-9','real-economy-v1-10','real-economy-v1-11','real-economy-v1-12','real-economy-v1-13','real-economy-v1-14','real-economy-v1-15','real-economy-v1-15-trade','real-economy-v1-15-supply','real-economy-v1-16','real-economy-v1-17','real-economy-v1-18','real-economy-v1-19','real-economy-v1-20','real-economy-v1-21','real-economy-v1-22','real-economy-v1-23'):
                        living = profile if name == LIVING_PROFILE else read(economy_source(dict(economy=LIVING_PROFILE, ordinaryNpcCount=3), lab.workspace))
                        plans, guides = living_plans(living)
                        previous = read(economy_source(dict(economy=INDUSTRIAL_PROFILE, ordinaryNpcCount=3), lab.workspace))
                        plans += industrial_plans(previous)
                        if name in ('real-economy-v1-5', 'real-economy-v1-6','real-economy-v1-7','real-economy-v1-8','real-economy-v1-9','real-economy-v1-10','real-economy-v1-11','real-economy-v1-12','real-economy-v1-13','real-economy-v1-14','real-economy-v1-15','real-economy-v1-15-trade','real-economy-v1-15-supply','real-economy-v1-16','real-economy-v1-17','real-economy-v1-18','real-economy-v1-19','real-economy-v1-20','real-economy-v1-21','real-economy-v1-22','real-economy-v1-23'):
                            from research_lab_presets import production_plans
                            current, notes = production_plans(profile if name.endswith('-5') else read(economy_source(dict(economy='real-economy-v1-5', ordinaryNpcCount=3), lab.workspace)))
                            plans = current + plans
                            guides.update(notes)
                    if name in ('real-economy-v1-7','real-economy-v1-8','real-economy-v1-9','real-economy-v1-10','real-economy-v1-11','real-economy-v1-12','real-economy-v1-13','real-economy-v1-14','real-economy-v1-15','real-economy-v1-15-trade','real-economy-v1-15-supply','real-economy-v1-16','real-economy-v1-17','real-economy-v1-18','real-economy-v1-19','real-economy-v1-20','real-economy-v1-21','real-economy-v1-22','real-economy-v1-23'):
                        from research_lab_presets import industry_plans
                        additions, notes = industry_plans()
                        plans = additions + plans
                        guides.update(notes)
                    if name in ('real-economy-v1-8','real-economy-v1-9','real-economy-v1-10','real-economy-v1-11','real-economy-v1-12','real-economy-v1-13','real-economy-v1-14','real-economy-v1-15','real-economy-v1-15-trade','real-economy-v1-15-supply','real-economy-v1-16','real-economy-v1-17','real-economy-v1-18','real-economy-v1-19','real-economy-v1-20','real-economy-v1-21','real-economy-v1-22','real-economy-v1-23'):
                        from research_lab_presets import automation_plans, entrepreneur_plans, planning_plans
                        additions, notes = automation_plans()
                        versions, explanations = entrepreneur_plans()
                        planning, descriptions = planning_plans()
                        notes.update(descriptions)
                        recovery, descriptions = planning_plans(recovery=True)
                        notes.update(descriptions)
                        additions = recovery + planning + versions + additions
                        notes.update(explanations)
                        plans = additions + plans
                        guides.update(notes)
                    return self.send(200, dict(fields=economy_fields(profile), templates=TEMPLATES, npc=profile['npc'],
                                               plans=plans, guides=guides))
                if path=='/api/profiles':return self.send(200,lab.views.profiles())
                if path=='/api/profile':
                    from research_lab import read
                    profile=next((p for p in lab.views.profiles() if p['id']==q['id']),None)
                    if profile is None:raise ValueError('Неизвестный профиль')
                    target=Path(profile['path']).resolve()
                    if not target.is_relative_to(lab.workspace/'profiles'):raise ValueError('Недопустимый профиль')
                    return self.send(200,read(target))
                if path=='/api/config':
                    from research_lab import read,source
                    from research_lab_presets import MAPS
                    map_path=q.get('map',DEFAULT['scenario']);choice=next((m for m in MAPS if m['path']==map_path),{})
                    profile=choice.get('economy','config/economy.json')
                    return self.send(200,dict(economy=read(ROOT/profile),economyPath=profile,scenario=read(source(map_path,lab.workspace))))
                if path=='/api/describe':return self.send(200,lab.views.describe(q['id']))
                if path=='/api/preview':return self.send(200,lab.views.preview(q['id'],q['path'],q.get('cursor',0),q.get('tail','0')))
                if path=='/api/economy':
                    from research_city_report import report
                    folder=(lab.views.folder(q['id'])/lab.views.attempt(q['id'],q['job'],q['attempt'])).resolve()
                    if not folder.is_relative_to(lab.views.folder(q['id']).resolve()):raise ValueError('Недопустимый путь')
                    return self.send(200,report(folder))
                if path == '/api/hiring':
                    from research_lab import read
                    attempt = lab.views.attempt(q['id'], q['job'], q['attempt'])
                    return self.send(200, read(lab.views.file(q['id'], attempt+'/hiring-summary.json')))
                if path == '/api/inspection':
                    from research_inspection import catalog
                    return self.send(200, catalog(lab, q['id'], q['job'], q['attempt']))
                if path == '/api/inspection/download':
                    from research_inspection import package
                    tick = int(q['tick'])
                    host = dict(url=f'http://127.0.0.1:{self.server.server_port}/', instance=instance)
                    with package(lab, q['id'], q['job'], q['attempt'], tick, host) as stream:
                        stream.seek(0, 2)
                        length = stream.tell()
                        stream.seek(0)
                        self.send_response(200)
                        self.send_header('Content-Type', 'application/zip')
                        self.send_header('Content-Length', str(length))
                        self.send_header('Content-Disposition', f'attachment; filename="world-t{tick}.delsk-inspection"')
                        self.send_header('Cache-Control', 'no-store')
                        self.send_header('X-Content-Type-Options', 'nosniff')
                        self.end_headers()
                        shutil.copyfileobj(stream, self.wfile)
                    return
                if path=='/api/world':return self.send(200,lab.views.world(q['id'],q['job'],q['attempt'],q['tick'],q.get('checkpoint')=='true'))
                if path=='/api/chart':return self.send(200,lab.views.chart(q['id'],q['job'],q['attempt'],q.get('metric','cash_minor'),q.get('first',0),q.get('last',10000),q.get('actor',''),q.get('view','cumulative')))
                if path=='/api/overview-charts':
                    start = time.monotonic()
                    result = lab.views.overview_charts(q['id'], q['job'], q['attempt'], q.get('first',0),
                                                       q.get('last',1_000_000), q.get('view','cumulative'))
                    return self.send(200, result | {'aggregationMs': (time.monotonic()-start)*1000})
                if path=='/api/actor':return self.send(200,lab.views.actor(q['id'],q['job'],q['attempt'],q['actor']))
                if path=='/api/decision-export':
                    from research_decision_archive import Archive, NAME
                    prefix = lab.views.attempt(q['id'],q['job'],q['attempt'])
                    source = lab.views.file(q['id'],prefix+'/'+NAME,download=True)
                    cursor, actor = int(q['cursor']), int(q['actor'])
                    with Archive(source) as archive:
                        if not 0 <= cursor < len(archive.rows) or archive.rows[cursor][1] != actor:
                            raise ValueError('Запись не принадлежит выбранному участнику')
                        return self.send(200,archive.line(cursor),'application/octet-stream')
                if path=='/api/diary':
                    from research_diary import page
                    return self.send(200,page(lab.views,q))
                if path=='/api/decisions':
                    return self.send(200,lab.views.decision_history(q['id'],q['job'],q['attempt'],q['actor'],
                        q.get('first',0),q.get('last',1_000_000),q.get('cursor',0),q.get('mode',''),q.get('search',''),q.get('detail')=='true'))
                if path=='/api/journal':return self.send(200,lab.views.journal(q['id'],q['job'],q['attempt'],q['kind'],q.get('cursor',0),q.get('actor',''),q.get('search',''),q.get('important','false'),q.get('tick','')))
                if path == '/api/state':
                    return self.send(200, lab.snapshot())
                if path == '/api/science/catalog':
                    from research_experiment import catalog
                    return self.send(200, catalog())
                if path == '/api/science/study':
                    from research_experiment import load_study
                    return self.send(200, load_study(lab, q['id']))
                if path == '/api/science/chart':
                    from research_experiment import chart
                    return self.send(200, chart(lab, q['id'], q['metric']))
                if path == '/api/science/report':
                    folder = (lab.workspace/q['id']).resolve()
                    target = (folder/'analysis'/'report.html').resolve()
                    if not folder.is_dir() or not folder.is_relative_to(lab.workspace.resolve()) or not target.is_file() or not target.is_relative_to(folder):
                        raise ValueError('Отчёт ещё не сформирован')
                    return self.send(200, target.read_bytes(), 'text/html; charset=utf-8')
                if path.startswith('/evidence-zip/') and path.endswith('.zip'):
                    from research_evidence import create
                    key = unquote(path[len('/evidence-zip/'):-4])
                    with tempfile.TemporaryFile() as stream:
                        with lab.lock:
                            series = next((s for s in lab.series if s['id'] == key), None)
                            if series is None:
                                raise ValueError('Неизвестная серия')
                            create(lab.views.folder(key), series, stream)
                        length = stream.tell()
                        stream.seek(0)
                        self.send_response(200)
                        self.send_header('Content-Type', 'application/zip')
                        self.send_header('Content-Length', str(length))
                        self.send_header('Content-Disposition', 'attachment; filename="evidence.zip"')
                        self.send_header('Cache-Control', 'no-store')
                        self.send_header('X-Content-Type-Options', 'nosniff')
                        self.end_headers()
                        shutil.copyfileobj(stream, self.wfile)
                    return
                if path.startswith('/science-zip/') and path.endswith('.zip'):
                    key = unquote(path[len('/science-zip/'):-4])
                    folder = (lab.workspace/key).resolve()
                    target = (folder/'analysis'/'results.zip').resolve()
                    if not folder.is_relative_to(lab.workspace.resolve()) or not target.is_file() or not target.is_relative_to(folder):
                        raise ValueError('Архив отчёта ещё не сформирован')
                    self.send_response(200)
                    self.send_header('Content-Type', 'application/zip')
                    self.send_header('Content-Length', str(target.stat().st_size))
                    self.send_header('Content-Disposition', 'attachment; filename="results.zip"')
                    self.send_header('Cache-Control', 'no-store')
                    self.send_header('X-Content-Type-Options', 'nosniff')
                    self.end_headers()
                    with target.open('rb') as stream:
                        shutil.copyfileobj(stream, self.wfile)
                    return
                if path == '/api/version':
                    return self.send(200, status())
                if path == '/api/catalog':
                    from research_lab import MAX_TIMEOUT, ORDINARY_TICKS, PROFILE_CATALOG
                    from research_lab_presets import MAPS, FACTOR_LABELS, presets, real_economy_plans, sustainable_plans
                    from research_catalog import POLICIES
                    from research_lab import LAB_PROFILE
                    plan = new_lab_plan()
                    profiles = sorted(ordered_profiles(PROFILE_CATALOG), key=lambda row: (
                        not row.get('labCurrent'), not row.get('industrialOpening'),
                        tuple(-int(v) for v in row['version'].split('.')) if row.get('industrialOpening') else ()))
                    check = status()
                    return self.send(200, dict(hostVersion=version, hostStale=not check['current'], verification=check, default=DEFAULT, factors=FACTORS, presets=presets(), maps=MAPS, factorLabels=FACTOR_LABELS,
                        city=dict(maps=[dict(m, economy=plan["economy"], profile=LAB_PROFILE["id"]) for m in CITY_MAPS],
                                  policies=POLICIES, industries=industries, background=previous_guides(), profiles=profiles, comparisons=real_economy_plans()+sustainable_plans(),
                                  plan=plan, ticks=[120,1000,3000,5000,10000,20000,50000,100000]),
                        limits=dict(ticks=10000, ordinaryTicks=ORDINARY_TICKS, timeoutSeconds=MAX_TIMEOUT, recording=['brief','normal','detailed']),
                        scenarios=[p.relative_to(ROOT).as_posix() for p in sorted((ROOT/'scenarios').glob('*.json')) if 'controllers' not in p.name]))
                if path.startswith('/archives/') and path.endswith('.zip'):
                    key = unquote(path[len('/archives/'):-4])
                    # Only a known series can be archived; no filesystem path is accepted.
                    with tempfile.TemporaryFile() as stream:
                        with lab.lock:
                            series = next((s for s in lab.series if s['id'] == key), None)
                            if series is None:
                                raise ValueError('Неизвестная серия')
                            if any(j['status'] == 'running' for j in series['jobs']):
                                raise ValueError('Дождитесь завершения активного прогона или поставьте очередь на паузу')
                            folder = lab.views.folder(key)
                            if not folder.is_dir():
                                raise ValueError('Каталог серии отсутствует')
                            with zipfile.ZipFile(stream, 'w', zipfile.ZIP_DEFLATED) as archive:
                                for file in sorted(folder.rglob('*')):
                                    if file.is_file():
                                        if file.is_symlink() or not file.resolve().is_relative_to(folder):
                                            raise ValueError('Unexpected link in series')
                                        archive.write(file, key+'/'+str(file.relative_to(folder)).replace('\\', '/'))
                        length = stream.tell()
                        stream.seek(0)
                        self.send_response(200)
                        self.send_header('Content-Type', 'application/zip')
                        self.send_header('Content-Length', str(length))
                        self.send_header('Content-Disposition', 'attachment; filename="'+key+'.zip"')
                        self.send_header('Cache-Control', 'no-store')
                        self.send_header('X-Content-Type-Options', 'nosniff')
                        self.end_headers()
                        shutil.copyfileobj(stream, self.wfile)
                        return
                if path.startswith('/files/'):
                    raw=unquote(path[7:]).replace('\\','/').lstrip('/')
                    parts=raw.split('/',1)
                    if len(parts)!=2:raise ValueError('Unknown result file')
                    target=lab.views.file(parts[0],parts[1], download=True)
                    self.send_response(200)
                    self.send_header('Content-Type','application/octet-stream')
                    self.send_header('Content-Length',str(target.stat().st_size))
                    self.send_header('X-Content-Type-Options','nosniff')
                    self.send_header('Cache-Control','no-store')
                    self.end_headers()
                    with target.open('rb') as stream:shutil.copyfileobj(stream,self.wfile)
                    return
                return self.send(404, {'error':'Unknown route'})
            except (ValueError, OSError,KeyError,TypeError) as e:
                return self.send(400, {'error':str(e)})

        def do_POST(self):
            if self.path == '/api/update':
                return self.post_response()
            return self.admit(self.post_response)

        def post_response(self):
            if not self.authorized():
                return self.send(403, {'error':'Local researcher token required'})
            if stopping.is_set():
                return self.send(409, {'error':'Лаборатория завершает работу; новые задания не запускаются'})
            try:
                size = int(self.headers.get('Content-Length', '0'))
                if not 0 < size <= 2*1024*1024:
                    raise ValueError('Use a JSON body up to2MiB')
                data = json.loads(self.rfile.read(size), object_pairs_hook=unique)
                if self.path == '/api/exports':
                    return self.send(200, jobs.request(data))
                if self.path == '/api/exports/cancel':
                    return self.send(200, jobs.stop(data))
                if self.path == '/api/exports/clear':
                    return self.send(200, jobs.storage(clear=True))
                if self.path == '/api/preferences':
                    return self.send(200, jobs.preferences(data))
                if self.path == '/api/update':
                    if data.get('instance') != instance or data.get('project') != initial['project']:
                        raise ValueError('Изменился владелец очереди')
                    # Проверка простоя и запрет новых операций неделимы. Не снимаем ручную паузу.
                    caller = data.get('client')
                    if caller and (not isinstance(caller, dict) or set(caller) != {'build','catalog'}
                                   or not re.fullmatch('[a-f0-9]{32}', caller['build'])
                                   or not re.fullmatch('[a-f0-9]{64}', caller['catalog'])):
                        raise ValueError('Не подтверждена версия клиента')
                    with gate:
                        if caller and not stopping.is_set():
                            next_client.update(caller)
                        if stopping.is_set() or busy():
                            return self.send(200, dict(stopping=False, busy=True))
                        with lab.lock:
                            if busy():
                                return self.send(200, dict(stopping=False, busy=True))
                            stopping.set()
                            self.server.restart = not data.get('handoff')
                            lab.request_stop()
                    try:
                        return self.send(200, dict(stopping=True))
                    finally:
                        threading.Thread(target=self.server.shutdown, daemon=True).start()
                # Между показом формы и нажатием кнопки файлы могли измениться.
                if self.path == '/api/science/start' or (self.path == '/api/queue' and 'ordinaryNpcCount' in data):
                    check = status()
                    if not check['current']:
                        return self.send(409, dict(error=' '.join(check['issues'])+' Обновите лабораторию.'))
                if self.path == '/api/bench':
                    from research_lab import integer
                    from research_lab_launch import RUNNER
                    if not integer(data.get('rate'), 0, 1000000):
                        raise ValueError('Укажите цену тика в сотых монеты')
                    result = subprocess.run(['dotnet', str(RUNNER), '--economic-bench', str(data['rate'])],
                                            cwd=ROOT, timeout=90, capture_output=True, encoding='utf-8')
                    if result.returncode:
                        raise ValueError(result.stderr[-1200:])
                    rows = json.loads(result.stdout)
                    report = dict(version=1, rate=data['rate'], rows=rows)
                    write(lab.workspace/'diagnostics'/(uuid.uuid4().hex+'.json'), report)
                    return self.send(200, report)
                if self.path=='/api/automation/translate':
                    from research_automation import translate
                    if data.get('enabled') and not data.get('lookup') and not data.get('separate') and any(
                            j['status']=='running' and (j.get('progress') or {}).get('status')!='paused'
                            for series in lab.series if series['plan'].get('mode')=='hybrid' for j in series['jobs']):
                        raise ValueError('Перевод на игровом сервере отложен до паузы или завершения мира')
                    return self.send(200,translate(lab.workspace,data))
                if self.path=='/api/manage':return self.send(200,lab.views.manage(data))
                if self.path=='/api/calibrate':
                    from research_calibration import start
                    return self.send(200,start(lab,data.get('cancel',False)))
                if self.path=='/api/executors':
                    with lab.lock:
                        if lab.thread or lab.stopping or (lab.tuning or {}).get('running'):
                            raise ValueError('Дождитесь завершения активных запусков')
                        lab.tuning=dict(running=True,message='Проверка подключений')
                    try:
                        lab.pool.start(lab.policy,lab.hardware['gpus'])
                        lab.pool.verify()
                    finally:
                        lab.pool.close()
                        lab.tuning=dict(running=False,message='Проверка завершена. См. таблицу подключений')
                    return self.send(200,lab.pool.snapshot())
                if self.path=='/api/opening':
                    return self.send(200,lab.enqueue(data['plan'],preview_opening=True))
                if self.path=='/api/resource-plan':
                    import research_resources as resources
                    return self.send(200,resources.preview(lab.hardware|resources.memory(),lab.policy,
                        lab.calibrated,data['plan'],data['count']))
                if self.path=='/api/resources':return self.send(200,lab.configure(data))
                if self.path=='/api/control':return self.send(200,lab.views.control(data['id'],data['action'],data.get('job'),data.get('attempt')))
                if self.path=='/api/resume-attempt':
                    lab.resume_job(data['id'], data['job'], data['attempt'])
                    return self.send(200,lab.snapshot())
                if self.path=='/api/profiles':return self.send(200,lab.views.save_profile(data))
                if self.path=='/api/strategy/probe':
                    from research_strategy import probe
                    return self.send(200,probe(data))
                if self.path=='/api/strategy/choose':
                    from research_strategy import choose
                    from research_lab import read
                    allowed=set(data.get('profiles',[]))
                    candidates=[dict(id=p['id'],value=read(Path(p['path']))) for p in lab.views.profiles()
                                if p['kind']=='strategy' and p['id'] in allowed]
                    from research_executors import address
                    from collections import Counter
                    occupied_slots=Counter(address(t['url']) for t in lab.pool.snapshot()['active'])
                    selected=choose(candidates,lab.monitor.sample()['gpus'],occupied_slots)
                    return self.send(200,dict(id=selected['id']))
                if self.path=='/api/models':
                    from research_workspace import model_tags
                    return self.send(200,model_tags(data['endpoint'], data.get('provider', 'ollama')))
                if self.path == '/api/science/preview':
                    from research_experiment import build_plan
                    return self.send(200, build_plan(data))
                if self.path == '/api/science/start':
                    from research_experiment import build_plan
                    plan = build_plan(data)['plan']
                    key = lab.enqueue(plan)
                    lab.start()
                    return self.send(200, dict(id=key))
                if self.path == '/api/science/analyze':
                    import copy
                    from research_experiment import analyze_snapshot
                    with lab.lock:
                        series = next((item for item in lab.series if item['id']==data['id']), None)
                        if series is None:
                            raise ValueError('Исследование не найдено')
                        snapshot = copy.deepcopy(series)
                    study = analyze_snapshot(lab.workspace, snapshot, force=bool(data.get('force')))
                    if study is None:
                        raise ValueError('У этой серии нет описания научного исследования')
                    return self.send(200, study)
                if self.path == '/api/science/retry':
                    lab.retry_jobs(data['id'], data.get('job'))
                    return self.send(200, lab.snapshot())
                if self.path == '/api/science/open':
                    from research_experiment import open_folder
                    return self.send(200, open_folder(lab, data['id']))
                if self.path == '/api/hiring/start':
                    key = lab.enqueue(data)
                    lab.start()
                    return self.send(200, dict(id=key))
                if self.path == '/api/queue':
                    return self.send(200, dict(id=lab.enqueue(data)))
                if self.path == '/api/pause':
                    lab.pause()
                elif self.path in ('/api/shutdown', '/api/restart'):
                    with lab.lock:
                        if stopping.is_set() or data.get('instance', instance) != instance:
                            raise ValueError('Изменился владелец очереди')
                        lab.request_stop()
                        self.server.restart = self.path == '/api/restart'
                        stopping.set()
                    try:
                        return self.send(200, dict(stopping=True))
                    finally:
                        threading.Thread(target=self.server.shutdown, daemon=True).start()
                elif self.path in ('/api/start', '/api/resume', '/api/retry'):
                    with lab.lock:
                        if stopping.is_set():
                            raise ValueError('Лаборатория завершает работу')
                        lab.start(retry=self.path == '/api/retry')
                elif self.path == '/api/compare':
                    return self.send(200, lab.compare(data['selected']))
                else:
                    return self.send(404, {'error':'Unknown route'})
                return self.send(200, lab.snapshot())
            except (ValueError, KeyError, TypeError, OSError, subprocess.TimeoutExpired) as e:
                return self.send(400, {'error':str(e)})
    class Server(ThreadingHTTPServer):
        def server_close(self):
            try:
                super().server_close()
            finally:
                jobs.close()
                if getattr(lab, 'exports', None) is jobs:
                    lab.exports = None

    jobs = Exports(lab)
    try:
        server = Server(('127.0.0.1', port), Handler)
    except Exception:
        jobs.close()
        raise
    lab.exports = jobs
    # Finish admitted validation/download requests before the owner releases its queue lock.
    server.daemon_threads = False
    server.next_client = next_client
    server.check_version = status
    server.version = version
    server.restart = False
    server.instance_id = instance
    server.stopping = stopping
    return server


def serve(lab, port, launch_browser=False, ready=None, *, installed=False, client=None):
    server = make_server(lab, port, installed=installed, client=client)
    url = f'http://127.0.0.1:{server.server_port}/'
    host_file = lab.workspace/'host.json'
    from research_lab_launch import open_browser, running_host
    record = dict(url=url, instance=server.instance_id, version=server.version)
    worker = threading.Thread(target=server.serve_forever, daemon=True)
    worker.start()
    try:
        write(host_file, record)
        verified = running_host(lab.workspace)
        if not verified or verified['instance'] != server.instance_id:
            raise ValueError('Не подтверждена готовность локального сервера')
        print('Лаборатория готова: '+url+'\nРезультаты: '+str(lab.workspace), flush=True)
        opened = open_browser(url) if launch_browser else None
        check = server.check_version()
        result = dict(browserOpened=opened, **verified)
        result['stale'] = not check['current']
        result['message'] = ' '.join(check['issues'])
        write(lab.workspace/'startup'/'last-launch.json', result)
        if ready is not None:
            ready(**result)
        while worker.is_alive():
            worker.join(.3)
    except KeyboardInterrupt:
        pass
    finally:
        server.stopping.set()
        server.shutdown()
        try:
            lab.request_stop()
            if hasattr(lab,'probe_thread'):
                lab.probe_thread.join(10)
            thread = lab.thread
            if thread is not None:
                thread.join(145)
                if thread.is_alive():
                    raise ValueError('Очередь не завершилась за 145 с. Перезапуск остановлен.')
        finally:
            server.server_close()
            if host_file.is_file() and json.loads(host_file.read_text(encoding='utf-8')).get('instance') == server.instance_id:
                host_file.unlink(missing_ok=True)
    if server.restart and client is not None:
        client.update(server.next_client)
    return server.server_port if server.restart else None
