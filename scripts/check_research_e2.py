#!/usr/bin/env python3
"""Целевые проверки E2 с реальным Runner и управляемым локальным HTTP."""
import argparse
import copy
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import subprocess
import threading
import time

from research_lab import Lab, ROOT, read, run_checked, write
from research_actor import export_lines


def drain(lab):
    with lab.lock:
        lab.paused = False
    lab.drain()


def result(lab, key, job=0):
    cell = lab.views.series(key)['jobs'][job]
    return cell, lab.workspace/cell['result']


def recover(workspace, base, damaged_primary=False):
    plan = {key: value for key, value in base.items() if not key.startswith('model')}
    plan.update(id='e2-recovery', mode='algorithmic', factors=[], seeds=[201], checkpointInterval=50, measurementTick=40)
    interrupted = False
    boundary = 100 if damaged_primary else 50

    def executor(name, timeout, logs, command):
        nonlocal interrupted
        if interrupted or name.startswith('validate') or '-a1' not in name:
            return run_checked(name, timeout, logs, command)
        folder = Path(command[command.index('--output')+1])
        logs.mkdir(exist_ok=True, parents=True)
        start = time.monotonic()
        with (logs/(name+'.stdout.log')).open('wb') as stdout, (logs/(name+'.stderr.log')).open('wb') as stderr:
            with subprocess.Popen(command, stdout=stdout, stderr=stderr) as runner:
                try:
                    while runner.poll() is None and time.monotonic()-start < 60:
                        if (folder/'run-progress.json').is_file() and read(folder/'run-progress.json').get('checkpointTick') == boundary:
                            interrupted = True
                            break
                        time.sleep(.025)
                    assert interrupted, f'Runner did not persist t{boundary}'
                finally:
                    if runner.poll() is None:
                        runner.kill()
                    runner.wait(10)
        return runner.returncode, {'elapsed_seconds':time.monotonic()-start}

    lab = Lab(workspace, executor)
    key = lab.enqueue(plan)
    drain(lab)
    cell, attempt = result(lab, key)
    assert cell['status'] == 'failed' and cell['diagnostics']['1']['checkpointTick'] == boundary, cell.get('diagnostics')
    assert attempt.is_dir() and cell['diagnostics']['1']['heartbeatAt']
    if damaged_primary:
        primary = attempt.with_name(attempt.name+'-world.save.json')
        assert primary.with_suffix('.json.bak').is_file()
        primary.write_text('{damaged fixture primary', encoding='utf-8')
    lab.resume_job(key, cell['id'], 1)
    thread = lab.thread
    if thread is not None:
        thread.join(120)
    cell, resumed = result(lab, key)
    assert cell['status'] == 'succeeded' and cell['attemptOrigins']['2'] == 1, cell.get('error')
    assert read(resumed/'run-progress.json')['startTick']==50
    uninterrupted = lab.enqueue(plan | {'id':'e2-continuous'})
    drain(lab)
    cell, continuous = result(lab, uninterrupted)
    assert cell['status'] == 'succeeded', cell.get('error')
    for key in ('stateHash','controllerStateHash','controllerDecisionTurns'):
        assert read(resumed/'summary.json')[key] == read(continuous/'summary.json')[key], key
    for name in ('agents.csv','metrics.csv','labor.csv','commands.jsonl','events.jsonl','ledger.jsonl','economy-samples.jsonl'):
        assert (resumed/name).read_bytes() == (continuous/name).read_bytes(), name
    for name in ('measurement.json','economy-diagnostics.json'):
        assert read(resumed/name) == read(continuous/name), name
    assert read(resumed/'decisions-storage.json')['sha256'] == read(continuous/'decisions-storage.json')['sha256']
    print(f'recovery: killed after t{boundary}, restored t50, matched continuous t200 across 13 checks', flush=True)


def fixture_models(workspace, base):
    profile = {'case':'valid', 'calls':0}

    class Fixture(BaseHTTPRequestHandler):
        def log_message(self, *_):
            pass

        def reply(self, body, code=200):
            payload = json.dumps(body).encode()
            self.send_response(code)
            self.send_header('Content-Type', 'application/json')
            self.send_header('Content-Length', str(len(payload)))
            self.end_headers()
            try:
                self.wfile.write(payload)
            except (BrokenPipeError, ConnectionResetError):
                pass

        def do_GET(self):
            self.reply({'data':[{'id':'e2-fixture'}]}, 503 if profile['case']=='unavailable' else 200)

        def do_POST(self):
            request = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
            profile['calls'] += 1
            case = profile['case']
            schema = request['response_format']['json_schema']['schema']['properties']
            intent = {name: rules['enum'][0] for name, rules in schema.items() if 'enum' in rules}
            intent.update(optionId=schema['optionId']['enum'][0], reasonSummary='First ranked option in the HTTP fixture')
            if case == 'timeout':
                time.sleep(1.5)
            if case == 'http-error':
                return self.reply({}, 503)
            answer = 'invalid' if case == 'invalid' else json.dumps(intent)
            self.reply({'choices':[{'message':{'role':'assistant','content':answer},'finish_reason':'stop'}],
                        'usage':{'prompt_tokens':40,'completion_tokens':20}})

    with ThreadingHTTPServer(('127.0.0.1', 0), Fixture) as server:
        threading.Thread(target=server.serve_forever, daemon=True).start()
        try:
            lab = Lab(workspace)
            plan = copy.deepcopy(base)
            plan['seeds'] = [201]
            plan['modelData']['openAi'].update(endpoint=f'http://127.0.0.1:{server.server_port}/',model='e2-fixture')
            plan['modelData']['runtime']['timeoutMilliseconds'] = 1000
            pair = lab.enqueue(plan)
            drain(lab)
            control, a = result(lab, pair)
            hybrid, b = result(lab, pair, 1)
            assert control['status'] == hybrid['status'] == 'succeeded', [control.get('error'),hybrid.get('error')]
            assert (a/'commands.jsonl').read_bytes() == (b/'commands.jsonl').read_bytes()
            assert read(a/'summary.json')['stateHash'] == read(b/'summary.json')['stateHash']
            requests = lambda folder: [json.loads(row['trace']['requestJson']) for row in export_lines(folder, 'model-decisions.jsonl')
                                      if row['trace']['resolution']=='Requested']
            assert requests(a) == requests(b) and requests(a)
            control_model, hybrid_model = read(a/'model-study.json'), read(b/'model-study.json')
            assert control_model['provider']=='ranked-control' and control_model['total']['apiSuccesses'] is None
            assert hybrid_model['total']['appliedDecisions'] > 0 and hybrid_model['total']['apiSuccesses'] == profile['calls']
            assert not (a/'model-transcripts.jsonl').exists()
            actor = lab.views.decision_history(pair, hybrid['id'], 1, 2, mode='model')
            requested = next(row for row in actor['rows'] if row['stage']=='Requested')
            payload = lab.views.decision_history(pair, hybrid['id'], 1, 2, cursor=requested['offset'], detail=True)
            assert payload['model']['prompt'] and payload['model']['response']
            assert any(r['sentAt'] for r in payload['model']['transport'])
            assert len(lab.views.overview_charts(pair, hybrid['id'], 1, 0, 200, 'cumulative')['metrics']) == 10
            print(f'matched: {len(requests(a))} identical decision slots and identical commands, HTTP fixture only in LLM arm', flush=True)
            for case, policy, expected in (
                ('timeout', 'stop', 'HttpTimeout'), ('unavailable', 'stop', 'RuntimeUnavailable'),
                ('invalid', 'continue', None), ('http-error', 'continue', None),
            ):
                profile['case'] = case
                key = lab.enqueue(plan | {'id':'e2-'+case, 'factors':[], 'modelStudy':policy, 'ticks':100})
                drain(lab)
                job, folder = result(lab, key)
                if expected:
                    assert job['status']=='failed' and job['diagnostics']['1']['code']==expected, job.get('diagnostics')
                else:
                    assert job['status']=='succeeded', job.get('diagnostics')
                    study = read(folder/'model-study.json')
                    assert study['status']=='completed-with-fallback' and study['total']['fallbacks'] > 0
                    assert study['total']['appliedDecisions']==0 and job['metrics']['ticks']==100
                print(f'fixture case: {case}/{policy} -> {job["status"]}', flush=True)
            advisory = plan | {'id':'e2-advisory', 'factors':[], 'modelTiming':'advisory', 'ticks':100}
            advisory.pop('modelStudy')
            key = lab.enqueue(advisory)
            drain(lab)
            job, folder = result(lab, key)
            assert job['status']=='succeeded' and job['metrics']['ticks']==100, job.get('error')
            assert not (folder/'model-study.json').exists()
            print('advisory: continued to t100 with unavailable HTTP responses', flush=True)
        finally:
            server.shutdown()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    plan = read(ROOT/'docs/research/e2/medium-llm-pilot.json')
    recover(args.output/'recovery', plan)
    recover(args.output/'backup', plan, damaged_primary=True)
    fixture_models(args.output/'models', plan)


if __name__ == '__main__':
    main()
