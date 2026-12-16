#!/usr/bin/env python3
"""Run one project check with a hard deadline and separate logs. Author: Шелестов Максим Евгеньевич."""
import argparse
import datetime
import json
import os
from pathlib import Path
import re
import signal
import subprocess
import sys
import time


def lab_wait(process, path, limit, started, receipt, grace):
    # Только для новой попытки UI. Файл управления сам по себе паузу не подтверждает.
    def read(file):
        try:
            value = json.loads(file.read_text(encoding='utf-8'))
            return value if isinstance(value, dict) else {}
        except (ValueError, OSError):
            return {}

    elapsed = -1
    confirmed = 0
    paused_at = cancelling = resuming = None
    published = deadline = None

    def finished(code):
        receipt['active_seconds'] = round(max(0, time.monotonic() - started - confirmed), 3)
        if deadline is not None:
            receipt.update(child_exit_code=code, forced=False, active_seconds=limit,
                           cleanup_seconds=round(time.monotonic() - (deadline - grace), 3))
            return 124
        return code

    while True:
        if process.poll() is not None:
            return finished(process.returncode)
        now = time.monotonic()
        p = read(path)
        wall = now - started
        age, pause = p.get('elapsedSeconds'), p.get('pauseSeconds')
        if (p.get('version') == 3 and isinstance(age, (int, float)) and isinstance(pause, (int, float))
                and elapsed < age <= wall + .1 and confirmed <= pause <= age):
            elapsed, confirmed = age, pause
            paused_at = now if p.get('status') == 'paused' else None
        action = read(path.with_name('control.json')).get('action')
        if action == 'running' and paused_at is not None:
            resuming = resuming or now
        else:
            resuming = None
        # После подтверждения остановки Runner может долго писать контрольную точку и архив.
        if p.get('status') in ('cancelled', 'stopping', 'checkpointing', 'exporting', 'preparing', 'completed'):
            cancelling = None
        elif cancelling is None and action == 'cancelled':
            cancelling = now

        # Между heartbeat (2 с) баланс заморожен. При выходе сверяем с точным
        # счётчиком Runner. Пропажа heartbeat на паузе не оставляет вечный процесс.
        credit = confirmed + (now - paused_at if paused_at is not None else 0)
        remaining = None if limit is None else limit - max(0, wall - credit)
        reason = None
        if deadline is not None or (remaining is not None and remaining <= 0):
            reason = 'active-limit'
            remaining = 0
            if deadline is None:
                # Отдельный сигнал имеет приоритет над поздней командой из вкладки.
                deadline = now + grace
                receipt.update(timed_out=True, cleanup_limit_seconds=grace)
                try:
                    path.parent.mkdir(parents=True, exist_ok=True)
                    path.with_name('run-timeout.json').write_text('{"reason":"active-limit"}', encoding='utf-8')
                except OSError as error:
                    receipt['stop_error'] = str(error)
        elif paused_at is not None and now - paused_at > 10:
            reason = 'heartbeat-lost'
        elif resuming is not None and now - resuming > 10:
            reason = 'resume-timeout'
        elif cancelling is not None and now - cancelling > 60:
            reason = 'cancel-timeout'
        state = dict(limitSeconds=limit, remainingSeconds=None if remaining is None else max(0, round(remaining, 1)),
                     paused=paused_at is not None, reason=reason)
        if deadline is not None:
            state['cleanupRemainingSeconds'] = max(0, round(deadline - now, 1))
        if (published is None or now - published >= 1 or reason != receipt['budget']['reason'] or
                receipt['budget']['paused'] != state['paused']):
            temporary = path.with_name('run-budget.tmp')
            try:
                temporary.write_text(json.dumps(state), encoding='utf-8')
                temporary.replace(path.with_name('run-budget.json'))
                published = now
            except OSError:
                pass
        receipt['budget'] = state
        if reason and (deadline is None or now >= deadline):
            receipt.update(forced=True, active_seconds=limit if deadline else round(wall - credit, 3))
            if deadline:
                receipt['cleanup_seconds'] = round(now - (deadline - grace), 3)
            raise subprocess.TimeoutExpired(process.args, limit)
        try:
            return finished(process.wait(timeout=min(.1, deadline - now if deadline is not None else .1)))
        except subprocess.TimeoutExpired:
            pass


parser = argparse.ArgumentParser()
parser.add_argument('--name', required=True)
timer = parser.add_mutually_exclusive_group()
timer.add_argument('--timeout', type=int, default=180)
timer.add_argument('--no-active-limit', action='store_true')
parser.add_argument('--log-directory', default='artifacts/checks')
parser.add_argument('--lab-progress', type=Path)
parser.add_argument('--lab-grace', type=int, default=120, choices=range(1,121), metavar='1..120')
parser.add_argument('command', nargs=argparse.REMAINDER)
args = parser.parse_args()
command = args.command[1:] if args.command[:1] == ['--'] else args.command
if not re.fullmatch(r'[a-zA-Z0-9_-]+', args.name) or not command or args.timeout <= 0:
    parser.error('Use a simple check name, positive timeout and command after --')
if args.no_active_limit:
    args.timeout = None
folder = Path(args.log_directory)
folder.mkdir(parents=True, exist_ok=True)
metadata = {'command': command, 'timeout_seconds': args.timeout,
            'started_at': datetime.datetime.now(datetime.timezone.utc).isoformat()}
started = time.monotonic()
env = os.environ.copy()
env.update(DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_NOLOGO='1', DOTNET_CLI_USE_MSBUILD_SERVER='0', MSBUILDDISABLENODEREUSE='1')
code = 1
with (folder / f'{args.name}.stdout.log').open('wb') as out, (folder / f'{args.name}.stderr.log').open('wb') as err:
    try:
        process = subprocess.Popen(command, stdout=out, stderr=err, env=env, start_new_session=os.name != 'nt')
        try:
            if args.lab_progress:
                code = lab_wait(process, args.lab_progress, args.timeout, started, metadata, args.lab_grace)
            else:
                code = process.wait(timeout=args.timeout)
        except subprocess.TimeoutExpired:
            metadata['timed_out'] = True
            code = 124
            try:
                if os.name == 'nt':
                    subprocess.run(['taskkill', '/PID', str(process.pid), '/T', '/F'], stdout=err, stderr=err, timeout=10, check=False)
                else:
                    os.killpg(process.pid, signal.SIGTERM)
                    try:
                        process.wait(timeout=5)
                    except subprocess.TimeoutExpired:
                        pass
                    # Потомок может игнорировать TERM, даже если его родитель уже вышел.
                    try:
                        os.killpg(process.pid, signal.SIGKILL)
                    except ProcessLookupError:
                        pass
                process.wait(timeout=10)
            except (OSError, subprocess.TimeoutExpired) as error:
                metadata['termination_error'] = str(error)
    except OSError as failure:
        err.write(str(failure).encode('utf-8'))
        metadata['launch_error'] = str(failure)
metadata.update(exit_code=code, elapsed_seconds=round(time.monotonic()-started, 3),
                finished_at=datetime.datetime.now(datetime.timezone.utc).isoformat())
(folder / f'{args.name}.json').write_text(json.dumps(metadata, ensure_ascii=False, indent=2), encoding='utf-8')
try:
    print(f'{args.name}: exit={code}; logs={folder}', flush=True)
except BrokenPipeError:
    # The console can disappear after a long check. Its exit code and receipt are already final.
    with open(os.devnull, 'wb') as sink:
        os.dup2(sink.fileno(), sys.stdout.fileno())
sys.exit(code if code >= 0 else 1)
