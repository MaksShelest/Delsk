#!/usr/bin/env python3
"""Browser, Runner, visibility, and decision replay checks for hidden hiring."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import threading

from playwright.sync_api import sync_playwright

from research_lab import Lab, ROOT, read, write
from research_lab_server import make_server
from research_hiring import PRESETS


def verify_journal(path):
    journal = [json.loads(line) for line in path.read_text(encoding='utf-8').splitlines()]

    def keys(row, allowed):
        assert row.keys() == set(allowed.split()), row

    def snapshot(row):
        keys(row, 'tick population unemployed companies')
        assert sum(c['workers'] for c in row['companies']) + row['unemployed'] == row['population']
        assert len(row['companies']) == 2
        for company in row['companies']:
            keys(company, 'name wageMinor postedWageMinor workers vacancies')
            assert company['vacancies'] + company['workers'] == 5

    def observation(observed):
        keys(observed, 'samples history')
        for s in observed['samples']:
            snapshot(s)
        for hire in observed['history']:
            keys(hire, 'tick company workersChanged')

    for row in journal:
        agent = row['input']
        keys(agent, 'phase current observation history options requiredExperiment mayFinish priorHypothesis')
        snapshot(agent['current'])
        if agent['observation']:
            observation(agent['observation'])
        for option in agent['options']:
            keys(option, 'id company wageMinor')
            assert not option['id'].startswith('holdout')
        for experiment in agent['history'] + ([row['result']] if row['result'] else []):
            keys(experiment, 'probe control experiment')
            observation(experiment['control'])
            observation(experiment['experiment'])
        assert row['source'] == 'algorithmic'
    return journal


def run(output, old_experiment):
    lab = Lab(output)
    server = make_server(lab, 0)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    runner = ['dotnet', str(ROOT/'src/Research.Runner/bin/Release/net10.0/Research.Runner.dll')]
    errors, tested = [], {}
    try:
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(executable_path=shutil.which('chromium'))
            page = browser.new_page(accept_downloads=True)
            page.on('pageerror', lambda error: errors.append(str(error)))
            url = f'http://127.0.0.1:{server.server_port}/'
            page.goto(url)
            for preset, title in PRESETS.items():
                page.get_by_role('button', name='Скрытое правило найма', exact=True).click()
                page.locator('#hiring-preset').select_option(preset)
                page.locator('#start-hiring').click()
                page.locator('#detail-name').get_by_text(title, exact=True).wait_for(timeout=60_000)
                page.locator('#hiring-download').wait_for(timeout=185_000)
                with page.expect_download() as downloaded:
                    page.locator('#hiring-download').click()
                archive = downloaded.value.path()
                series = lab.series[-1]
                job = series['jobs'][0]
                out = output/job['result']
                journal = out/'hiring-journal.jsonl'
                assert archive.read_bytes() == journal.read_bytes()
                entries = verify_journal(journal)
                registrations = [json.loads(line) for line in (out/'hiring-preregistration.jsonl')
                                 .read_text(encoding='utf-8').splitlines()]
                assert registrations == [{key: row[key] for key in ('episode', 'step', 'decision', 'source')}
                                         for row in entries]
                report = read(out/'hiring-summary.json')
                assert report['modelRequests'] == 0 and report['decisions'] == 'algorithmic', report
                assert len(report['scores']) == {'discovery':9, 'boundaries':3, 'change':4}[preset]
                replay = output/('replay-'+preset)
                inputs = output/series['id']/'inputs'
                subprocess.run([*runner, '--hidden-hiring', inputs/'economy.json', inputs/'scenario.json',
                                preset, '17', str(series['plan']['hiring']['pairs']), replay, '--recorded', journal],
                               check=True, timeout=180, cwd=ROOT)
                recorded = read(replay/'hiring-summary.json')
                assert recorded['decisions'] == 'recorded' and recorded['scores'] == report['scores']
                tested[preset] = dict(series=series['id'], journalRows=len(entries), groups=report['groups'])
            page.reload()
            page.get_by_role('button', name=PRESETS['discovery'], exact=True).click()
            page.locator('#hiring-download').wait_for(timeout=60_000)
            if old_experiment:
                page.get_by_role('button', name='Обзор', exact=True).click()
                page.get_by_role('button', name=old_experiment, exact=True).click()
                page.get_by_role('button', name='Экономика', exact=True).click()
                page.wait_for_function("() => document.querySelector('#economy-report').textContent.includes('vnext-i6c8d-economic-balance-1')")
            browser.close()
        assert not errors, errors
    finally:
        server.shutdown()
        server.server_close()
        thread.join()
    write(output/'check-hidden-hiring.json', dict(tested=tested, oldExperiment=old_experiment, browserErrors=errors))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', required=True, type=Path)
    parser.add_argument('--old-experiment', help='Title of an existing I6-C8D result to open again')
    args = parser.parse_args()
    run(args.output.resolve(), args.old_experiment)
