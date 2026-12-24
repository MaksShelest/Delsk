"""Startup support only; simulation remains in Research.Runner.
Author: Шелестов Максим Евгеньевич.
"""
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import sys
import urllib.request
from urllib.parse import urlsplit
import webbrowser
import threading

from run_research_series import prepare_dotnet, run_checked

ROOT = Path(__file__).resolve().parents[1]
RUNNER = ROOT/'src/Research.Runner/bin/Release/net10.0/Research.Runner.dll'
SDK_LINK = 'https://dotnet.microsoft.com/download/dotnet/10.0'
PYTHON_LINK = 'https://www.python.org/downloads/'
GIT_LINK = 'https://git-scm.com/download/win'


def expected_sdk():
    return json.loads((ROOT/'global.json').read_text(encoding='utf-8'))['sdk']['version']


def configure_text_io():
    """Русский текст не должен ронять запуск на кодовой странице Windows."""
    for stream in (sys.stdout, sys.stderr):
        reconfigure = getattr(stream, 'reconfigure', None)
        if reconfigure is None:
            continue
        try:
            reconfigure(encoding='utf-8', errors='replace')
        except (OSError, ValueError):
            continue


def say(text, stream=None):
    """Сообщение в консоль. Ошибка кодировки не прерывает лабораторию."""
    line = str(text) + '\n'
    stream = sys.stdout if stream is None else stream
    buffer = getattr(stream, 'buffer', None)
    if buffer is not None:
        try:
            stream.flush()
            buffer.write(line.encode('utf-8', errors='replace'))
            buffer.flush()
            return
        except (OSError, ValueError):
            pass
    try:
        stream.write(line)
        stream.flush()
    except (OSError, ValueError):
        try:
            stream.write(line.encode('utf-8', errors='replace').decode('ascii', errors='replace'))
            stream.flush()
        except (OSError, ValueError):
            return


def open_browser(url):
    opened = threading.Event()
    def request():
        try:
            if webbrowser.open(url, new=2):
                opened.set()
        except (webbrowser.Error, OSError):
            pass
    worker = threading.Thread(target=request, daemon=True)
    worker.start()
    worker.join(8)
    if not opened.is_set():
        say('Браузер не подтвердил открытие. Откройте адрес вручную: ' + url)
    return opened.is_set()


configure_text_io()


def git_head():
    """Реальный SHA или None. Отсутствие Git не считается версией опыта."""
    if not shutil.which('git') or not (ROOT/'.git').exists():
        return None
    try:
        sha = subprocess.check_output(['git', '-C', str(ROOT), 'rev-parse', 'HEAD'], text=True, timeout=10, stderr=subprocess.DEVNULL)
    except (subprocess.SubprocessError, OSError):
        return None
    if not isinstance(sha, str):
        return None
    sha = sha.strip()
    return sha if re.fullmatch(r'[0-9a-f]{40}', sha) else None


def git_dirty():
    """True, когда SHA нельзя считать описанием собранного кода."""
    if not shutil.which('git') or not (ROOT/'.git').exists():
        return True
    try:
        out = subprocess.check_output(['git', '-C', str(ROOT), 'status', '--porcelain', '--untracked-files=normal'], text=True, timeout=10, stderr=subprocess.DEVNULL)
    except (subprocess.SubprocessError, OSError):
        return True
    return not isinstance(out, str) or bool(out.strip())


def source_fingerprint():
    digest = hashlib.sha256()
    files = []
    for base in (ROOT/'src/Simulation.Core', ROOT/'src/Simulation.Hosting', ROOT/'src/Research.Runner', ROOT/'src/Agents.Algorithmic', ROOT/'src/Agents.Llm'):
        if not base.is_dir():
            continue
        for path in base.rglob('*'):
            if not path.is_file() or 'bin' in path.parts or 'obj' in path.parts:
                continue
            if path.suffix.lower() in {'.cs', '.csproj', '.props', '.targets'} or path.name == 'packages.lock.json':
                files.append(path)
    for extra in (ROOT/'global.json', ROOT/'Directory.Build.props', ROOT/'Directory.Build.targets',
                  ROOT/'config/vnext/economy-catalog.json', ROOT/'config/vnext/opening-industries.json',
                  ROOT/'config/vnext/npc-policies.json', ROOT/'config/vnext/production-1.15.json'):
        if extra.is_file():
            files.append(extra)
    for path in sorted(set(files)):
        digest.update(str(path.relative_to(ROOT)).encode())
        digest.update(b'\0')
        digest.update(path.read_bytes())
        digest.update(b'\0')
    return digest.hexdigest()


def assemblies_digest(hashes):
    digest = hashlib.sha256()
    for name, value in sorted(hashes.items()):
        digest.update(name.encode())
        digest.update(bytes.fromhex(value))
    return digest.hexdigest()


def runner_digest(runner=None):
    runner = runner or RUNNER
    return assemblies_digest({path.name: hashlib.sha256(path.read_bytes()).hexdigest()
                              for path in runner.parent.glob('*.dll')}) if runner.is_file() else None


def verified_attempt_commit(passport, manifest):
    """Историческую попытку сверяем только с файлами этой попытки."""
    build = passport.get('build') or {}
    hashes = passport.get('binaries')
    if not isinstance(build, dict) or not isinstance(hashes, dict) or 'Research.Runner.dll' not in hashes:
        return None
    sha = build.get('commit')
    if (build.get('version') != 2 or build.get('reason') != 'verified'
            or not isinstance(sha, str) or not re.fullmatch('[0-9a-f]{40}', sha) or sha != manifest.get('commit')
            or sha != passport.get('sha') or not all(isinstance(v, str) and re.fullmatch('[0-9a-f]{64}', v) for v in hashes.values())):
        return None
    return sha if assemblies_digest(hashes) == build.get('assembliesSha256') else None


def build_inputs():
    """Версия исходников на границе сборки. Текущий checkout во время экспорта не используется."""
    head = git_head()
    reason = 'no-git' if not head else 'dirty' if git_dirty() else 'verified'
    return dict(sources=source_fingerprint(), commit=head if reason == 'verified' else None, reason=reason)


def write_build_stamp(path, before, runner=None, package=None):
    after = build_inputs()
    if before['sources'] != after['sources']:
        raise ValueError('Исходники изменились во время сборки. Повторите запуск.')
    if before != after:
        after.update(commit=None, reason='checkout-changed')
    stamp = dict(version=2, sdk=expected_sdk(), assembliesSha256=runner_digest(runner), **after)
    if package is not None:
        # В комплекте нет исходников. Квитанция связывает поставленные DLL с файлами этой поставки.
        stamp['labFiles'] = lab_files(package)
    temporary = path.with_suffix('.tmp')
    temporary.write_text(json.dumps(stamp, indent=2) + '\n', encoding='utf-8')
    os.replace(temporary, path)


def runner_build(workspace):
    """Сверяем набор DLL с квитанцией конкретной сборки или комплекта Developer."""
    digest = runner_digest()
    reason = 'no-stamp'
    for path in (Path(workspace)/'startup'/'runner-stamp.json', RUNNER.with_name('runner-stamp.json')):
        try:
            stamp = json.loads(path.read_text(encoding='utf-8'))
        except (OSError, ValueError):
            continue
        if not isinstance(stamp, dict) or stamp.get('version') != 2:
            continue
        if not digest or stamp.get('assembliesSha256') != digest:
            reason = 'dll-mismatch'
            continue
        if stamp.get('reason') == 'verified' and not re.fullmatch('[0-9a-f]{40}', str(stamp.get('commit'))):
            continue
        if stamp.get('reason') != 'verified':
            stamp['commit'] = None
        return {key: stamp.get(key) for key in ('version', 'sdk', 'sources', 'assembliesSha256', 'commit', 'reason')}
    return dict(assembliesSha256=digest, commit=None, reason=reason)


def files_digest(root, paths):
    digest = hashlib.sha256()
    for path in sorted(paths):
        digest.update(path.relative_to(root).as_posix().encode() + b'\0')
        digest.update(hashlib.sha256(path.read_bytes()).digest())
    return digest.hexdigest()


def lab_files(root):
    scripts = root/'scripts'
    helpers = {'run_research_series.py','run_check.py','analyze_paired_series.py','full_economy_metrics.py','verify_results.py'}
    code = [p for p in scripts.glob('*.py') if p.name.startswith('research_') or p.name in helpers]
    code.extend(p for p in (root/'ResearchLab.cmd',root/'ResearchLab.sh') if p.is_file())
    return dict(python=files_digest(root, code),
                web=files_digest(root, (p for p in scripts.iterdir() if p.name.startswith('research_') and p.suffix in ('.html', '.css', '.js'))),
                catalog=hashlib.sha256((root/'config/vnext/economy-catalog.json').read_bytes()).hexdigest(),
                data=files_digest(root, (p for base in ('config','scenarios') for p in (root/base).rglob('*.json'))))


def components():
    # Сравниваем содержимое, включая незакоммиченные правки и поставки без Git.
    return dict(project=workspace_id(ROOT), runtime=platform.python_implementation()+' '+platform.python_version(),
                sources=source_fingerprint(),
                runner=runner_digest(), **lab_files(ROOT))


def version_id(parts):
    return hashlib.sha256(json.dumps(parts, sort_keys=True).encode()).hexdigest()


def host_version():
    return version_id(components())


def component_status(workspace, initial, installed, client, loaded_catalog):
    labels = dict(project='папка проекта', runtime='Python', sources='исходники Runner',
                  runner='сборка Runner', python='код лаборатории', web='интерфейс',
                  catalog='каталог экономик', data='карты и настройки')
    issues = []
    try:
        now = components()
        changed = [labels[k] for k in initial if now[k] != initial[k]]
        if changed:
            issues.append('Изменились локальные файлы (' + ', '.join(changed) + ').')
        if loaded_catalog != json.loads((ROOT/'config/vnext/economy-catalog.json').read_text(encoding='utf-8-sig')):
            issues.append('Сервер использует другой каталог экономик.')
        if installed:
            stamp = json.loads(RUNNER.with_name('runner-stamp.json').read_text(encoding='utf-8'))
            if (not isinstance(stamp, dict) or stamp.get('version') != 2 or not now['runner']
                    or stamp.get('assembliesSha256') != now['runner']
                    or stamp.get('labFiles') != {k:now[k] for k in ('python','web','catalog','data')}):
                issues.append('Состав комплекта Developer не подтверждён. Проверьте комплект целиком.')
        elif not fresh(workspace):
            issues.append('Сборка Runner не подтверждена исходниками. Нужна подготовка.')
        if client and client['catalog'] != now['catalog']:
            issues.append('Каталог запущенной игры отличается. Пересоберите или обновите клиент и откройте его заново.')
    except (OSError, ValueError, TypeError, KeyError) as error:
        issues.append('Не удалось проверить локальные файлы (' + type(error).__name__ + ').')
    return dict(current=not issues, issues=issues, build=version_id(initial), project=initial['project'],
                installed=installed, client=client.get('build') if client else None,
                runner=initial['runner'], root=str(ROOT))


def workspace_id(workspace):
    return hashlib.sha256(os.path.normcase(str(workspace.resolve())).encode()).hexdigest()


def fresh(workspace):
    path = Path(workspace)/'startup'/'runner-stamp.json'
    if not path.is_file() or not RUNNER.is_file():
        return False
    try:
        stamp = json.loads(path.read_text(encoding='utf-8'))
    except (OSError, ValueError):
        return False
    return (isinstance(stamp, dict) and stamp.get('version') == 2 and stamp.get('sdk') == expected_sdk()
            and (stamp.get('commit') or not git_head() or git_dirty())
            and stamp.get('sources') == source_fingerprint() and stamp.get('assembliesSha256') == runner_digest())


def diagnose(workspace, action):
    folder = Path(workspace)/'startup'
    folder.mkdir(parents=True, exist_ok=True)
    info = dict(python='.'.join(map(str, sys.version_info[:3])), platform=platform.platform(),
                sdkExpected=expected_sdk(), sdkFound=None, git=git_head() is not None, runner=RUNNER.is_file(),
                writable=os.access(folder, os.W_OK), action=action)
    report = folder/'environment.json'
    report.write_text(json.dumps(info, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    return info


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def local(url, route, token=None, body=None):
    client = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())
    headers = {'X-Lab-Token': token} if token else {}
    if body is not None:
        headers['Content-Type'] = 'application/json'
    request = urllib.request.Request(url + route, headers=headers,
                                     data=None if body is None else json.dumps(body).encode())
    with client.open(request, timeout=4) as response:
        payload = response.read(32 * 1024 * 1024)
    return json.loads(payload) if route else payload.decode()


def host_token(url):
    match = re.search("const token='([A-Za-z0-9_-]+)'", local(url, ''))
    if not match:
        raise ValueError('Не получен ключ управления лабораторией')
    return match[1]


class ForeignHost(RuntimeError):
    pass


def running_host(workspace, client=None, installed=None):
    """Только локальный экземпляр, подтвердивший и instance, и каталог очереди."""
    try:
        record = json.loads((workspace/'host.json').read_text(encoding='utf-8'))
        url = record['url']
        parsed = urlsplit(url)
        if not parsed.port or url != f'http://127.0.0.1:{parsed.port}/':
            return None
        health = local(url, 'api/health')
        instance = record['instance']
        if (not isinstance(instance, str) or not instance or health.get('application') != 'Delsk Research Lab'
                or health.get('instance') != instance):
            return None
        if 'workspace' in health:
            if health['workspace'] != workspace_id(workspace):
                return None
        else:
            # E4.2 публиковала каталог только в защищённом состоянии.
            if Path(local(url, 'api/state', host_token(url))['workspace']).resolve() != workspace.resolve():
                return None
        version = health.get('version')
        project = health.get('project')
        if project is not None and project != workspace_id(ROOT):
            raise ForeignHost('Эту очередь использует другая папка проекта. Откройте её в исходном приложении.')
        changed_client = bool(client and (client['build'] != health.get('client')
                                         or client['catalog'] != health.get('clientCatalog')))
        changed_mode = installed is not None and health.get('installed') != installed
        return dict(url=url, instance=instance, version=version, project=project, protocol=health.get('protocol', 0),
                    stale=version != host_version() or changed_client or changed_mode)
    except (OSError, ValueError, KeyError, TypeError, AttributeError):
        return None


def stop_host(workspace, record):
    url = record['url']
    token = host_token(url)
    current = running_host(workspace)
    if not current or current['instance'] != record['instance']:
        raise ValueError('Владелец очереди изменился. Повторите запуск.')
    if not current['project'] and workspace.resolve() != (ROOT/'artifacts/lab').resolve():
        raise ForeignHost('Каталог прежней установки не подтверждён. Завершите её через собственное меню.')
    if not current['version']:
        # На старом сервере shutdown сам не снимает ручную паузу Runner.
        state = local(url, 'api/pause', token, {})
        for series in state['series']:
            if 'hiring' not in series['plan'] and any(j['status'] == 'running' for j in series['jobs']):
                local(url, 'api/control', token, dict(id=series['id'], action='cancelled'))
    local(url, 'api/shutdown', token, dict(instance=record['instance']))


def replace_idle(workspace, record, client=None):
    """Возвращает только подтверждённое разрешение занять этот же порт и каталог."""
    url = record['url']
    token = host_token(url)
    if record['protocol'] == 2 and record['project'] == workspace_id(ROOT):
        reply = local(url, 'api/update', token, dict(instance=record['instance'], project=record['project'], handoff=True, client=client))
        return reply.get('stopping') is True
    # E4.3–E5.5 не публиковали корень. Общую папку установленной игры нельзя
    # приписать конкретной установке. У старого сервера в checkout проверяем
    # также защищённое состояние. Его server_close дожидается начатых загрузок.
    workspace = workspace.resolve()
    if not record['version'] or record['protocol'] or workspace != (ROOT/'artifacts/lab').resolve():
        return False
    state = local(url, 'api/state', token)
    resources = state.get('resources') or {}
    if (Path(state['workspace']).resolve() != workspace or state.get('running') is not False
            or resources.get('active') or (resources.get('tuning') or {}).get('running')
            or any(j['status'] == 'running' for s in state['series'] for j in s['jobs'])):
        return False
    return local(url, 'api/shutdown', token, dict(instance=record['instance'])).get('stopping') is True


def reopen(workspace, report=None, launch_browser=True, record=None):
    record = record or running_host(workspace)
    if record is None:
        return False
    say('Лаборатория уже работает. Открываю существующую очередь: '+record['url'])
    if record['stale']:
        say('Доступно обновление. Дождитесь окончания операций и откройте лабораторию снова. '
            'Для прежнего комплекта завершите старую лабораторию через её меню.')
    if record.get('protocol') == 2 and not record['stale']:
        check = local(record['url'], 'api/version', host_token(record['url']))
        if check.get('instance') != record['instance']:
            raise ValueError('Изменился владелец очереди')
        record['stale'] = check.get('current') is not True
        record['message'] = ' '.join(check.get('issues', []))
    opened = open_browser(record['url']) if launch_browser else None
    if report:
        report(status='existing', browserOpened=opened, **record)
    return True


def require_runtime():
    prepare_dotnet()
    try:
        output = subprocess.run(['dotnet','--list-runtimes'], capture_output=True, text=True, timeout=10)
        if output.returncode == 0 and re.search(r'^Microsoft\.NETCore\.App 10\.', output.stdout, re.MULTILINE):
            return
    except (OSError, subprocess.SubprocessError):
        pass
    raise ValueError('Не найден .NET Runtime 10. Установите его с ' + SDK_LINK)

def prepare(workspace):
    workspace = Path(workspace)
    logs = workspace/'startup'
    logs.mkdir(parents=True, exist_ok=True)
    if not os.access(logs, os.W_OK):
        raise ValueError('Нет права записи в ' + str(logs) + '. Лаборатория хранит там журналы запуска и не трогает старые опыты.')
    if fresh(workspace):
        diagnose(workspace, 'skip')
        say('Runner уже собран и соответствует исходникам. Повторная сборка не нужна.')
        return
    if not shutil.which('dotnet'):
        prepare_dotnet()
    if not shutil.which('dotnet'):
        diagnose(workspace, 'sdk-missing')
        raise ValueError('Не найден .NET SDK ' + expected_sdk() + '. Он нужен, чтобы собрать исследовательский runner; саму экономику считает этот runner, не Python. '
                         'Godot и Ollama для обычного опыта не нужны. Установите SDK ' + expected_sdk() + ' (не только runtime) с ' + SDK_LINK + ' и снова откройте ResearchLab.cmd.')
    try:
        version = subprocess.run(['dotnet', '--version'], capture_output=True, text=True, timeout=30, cwd=ROOT)
    except subprocess.TimeoutExpired as error:
        diagnose(workspace, 'sdk-timeout')
        raise ValueError('Проверка .NET SDK не завершилась за 30 секунд. Повторите запуск. Если зависание останется, проверьте установку SDK ' + expected_sdk() + '.') from error
    except OSError as error:
        diagnose(workspace, 'sdk-error')
        raise ValueError('Не удалось проверить .NET SDK: ' + str(error)) from error
    stdout = version.stdout if isinstance(version.stdout, str) else ''
    stderr = version.stderr if isinstance(version.stderr, str) else ''
    if version.returncode or stdout.strip() != expected_sdk():
        diagnose(workspace, 'sdk-mismatch')
        found = stdout.strip() or stderr.strip() or 'не определена'
        raise ValueError('Для этого checkout нужен .NET SDK ' + expected_sdk() + ' (roll-forward отключён). Сейчас: ' + found +
                         '. Установите именно эту версию с ' + SDK_LINK + ' рядом с другими SDK и повторите запуск.\n' + stderr.strip())
    before = build_inputs()
    for name, timeout, command in [
        ('restore', 180, ['dotnet', 'restore', 'src/Research.Runner/Research.Runner.csproj', '--locked-mode', '--disable-build-servers', '--disable-parallel', '-m:1']),
        ('build', 180, ['dotnet', 'build', 'src/Research.Runner/Research.Runner.csproj', '-c', 'Release', '--no-restore', '--no-incremental', '--disable-build-servers', '-m:1']),
    ]:
        say(('1/2 · Подготовка зависимостей' if name == 'restore' else '2/2 · Сборка исследовательского runner') +
            '… Первый запуск может занять несколько минут.')
        try:
            code, _ = run_checked('lab-' + name, timeout, logs, command)
        except subprocess.TimeoutExpired as error:
            diagnose(workspace, name + '-timeout')
            raise ValueError('Шаг ' + name + ' превысил ' + str(timeout) + ' с. Журнал: ' + str(logs) + '. Результаты опытов не удалялись.') from error
        if code:
            diagnose(workspace, name + '-failed')
            raise ValueError('Подготовка не завершена (' + name + ', код ' + str(code) + '). Журнал: ' + str(logs) +
                             '. Проверьте SDK и доступ к NuGet. Старые исследования сохранены.')
    if not RUNNER.is_file():
        diagnose(workspace, 'runner-missing')
        raise ValueError('Сборка завершилась, но файл runner не найден: ' + str(RUNNER))
    write_build_stamp(logs/'runner-stamp.json', before)
    diagnose(workspace, 'built')


def require_runner():
    if not RUNNER.is_file():
        raise ValueError('Runner ещё не собран. Запустите ResearchLab.cmd или добавьте --prepare к команде запуска.')


def lock_queue(owner,stream):
    """Один владелец, в том числе у отдельного каталога аппаратной проверки."""
    if os.name == 'nt':
        import msvcrt
        if owner.stat().st_size == 0:
            stream.write(b'0')
            stream.flush()
        stream.seek(0)
        msvcrt.locking(stream.fileno(),msvcrt.LK_NBLCK,1)
    else:
        import fcntl
        fcntl.flock(stream,fcntl.LOCK_EX|fcntl.LOCK_NB)
