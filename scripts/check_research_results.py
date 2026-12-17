"""Приёмка экспорта через «Результаты» до и после штатного перезапуска."""
import argparse
import gzip
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import time
import zipfile

from playwright.sync_api import expect, sync_playwright
from research_lab_launch import ROOT, prepare, running_host, stop_host


def wait_host(workspace, previous=None):
    until = time.monotonic()+45
    while time.monotonic() < until:
        host = running_host(workspace)
        if host and host['instance'] != previous:
            return host
        time.sleep(.1)
    raise AssertionError('Нет нового экземпляра лаборатории')


def start(page, workspace, title, ticks):
    page.click('nav [data-page=new]')
    if not page.is_visible('#city-form'):
        page.click('[data-city-form]')
    if not page.is_visible('#city-title'):
        page.click('#group-general summary')
    page.fill('#city-title', title)
    page.fill('#city-ticks', str(ticks))
    page.wait_for_selector('#start-city:enabled')
    plan = page.evaluate('buildCityPlan()')
    page.click('#start-city')
    expect(page.locator('#detail-name')).to_have_text(title, timeout=60000)
    page.locator('#runs [data-status=succeeded]').wait_for(state='attached', timeout=60000)
    series = page.evaluate("currentSeries()")
    resolved = json.loads((workspace/series['jobs'][0]['result']/'resolved-settings.json').read_text(encoding='utf-8'))
    assert (plan['economy'], plan['ticks'], plan['seeds'][0]) == (resolved['economy']['id'], resolved['horizon'], resolved['seed'])
    assert len(resolved['controllers']) == plan['ordinaryNpcCount']+1
    assert {c['state']['settings']['actorId'] for c in resolved['controllers']} == set(range(1,plan['ordinaryNpcCount']+2))
    assert all(c['state']['settings']['difficulty']==plan['ordinaryDifficulty'] for c in resolved['controllers'])
    return series['id']


def select(page, series):
    page.click('nav [data-page=catalog]')
    page.click(f'#catalog [data-open="{series}"]')
    expect(page.locator('#storage-state')).to_contain_text('данные сохранены', timeout=30000)


def download(page, button):
    with page.expect_download() as request:
        page.click('#'+button)
    if button == 'pack-analysis':
        assert not request.value.suggested_filename.endswith('-partial.zip'), request.value.suggested_filename
    return request.value.path()


def export(page, root, series):
    select(page, series)
    job = page.input_value('#job')
    prefix = f'runs/{job}/1/'
    source = root/series/prefix
    assert page.input_value('#attempt') == '1'
    page.click('#copy-path')
    expect(page.locator('#storage-path')).to_have_text(str(source))
    assert page.evaluate('navigator.clipboard.readText()') == str(source)
    page.click('#detail-tabs [data-tab=analysis]')
    health = page.locator('#simulation-health')
    expect(health).to_contain_text('Состояние симуляции')
    expect(health).to_contain_text('Завершено штатно')
    page.click('#analysis summary')
    page.click('#copy-analysis')
    expect(page.locator('#analysis-status')).to_contain_text('скопирован', timeout=30000)
    copied = page.evaluate('navigator.clipboard.readText()')
    assert page.locator('#analysis .exports button:visible').count() == 4
    with zipfile.ZipFile(download(page,'economy-analysis')) as compact:
        assert compact.testzip() is None
        assert 'economy.csv' in compact.namelist()
        assert all('/' not in n and not n.endswith(('.gz','.jsonl','.bak')) for n in compact.namelist())
        assert json.loads(compact.read('manifest.json'))['tick'] == 120
        assert json.loads(compact.read('analysis.json'))['tick'] == 120
    saved = download(page, 'save-analysis').read_text(encoding='utf-8')
    with zipfile.ZipFile(download(page, 'pack-analysis')) as archive:
        assert archive.testzip() is None
        index = json.loads(archive.read('manifest.json'))
        assert (series,job,1,0,120) == tuple(index[k] for k in ('series','job','attempt','startTick','tick'))
        assert not index['incomplete'] and index['reportState'] == 'ready', index['excluded']
        assert index['attemptComplete'] and index['seriesProgress']['complete']
        assert index['packageState'] == 'complete' and not index['unavailable']
        details = json.loads(archive.read('analysis.json'))
        assert details['tick'] == 120 and details['health']['quality'] == 'complete'
        assert all(p['movement'] and p['finance']['discrepancyMinor'] == 0 for p in details['participants'])
        for text in (copied, saved, archive.read('report.md').decode()):
            assert f'{series} / {job} / попытка 1' in text and 't120 из 120' in text and 'Производительность и ресурсы' in text
            assert 'Состояние симуляции' in text and 'NPC №2' in text and 'оплаченный сбыт' in text
        for name in ('resources.json','economy-samples.jsonl','metrics.csv','commands.jsonl','decisions.jsonl.gz'):
            raw = archive.read(prefix+name)
            assert raw == (source/name).read_bytes(), name
            assert hashlib.sha256(raw).hexdigest() == index['files'][prefix+name]['sha256']
        assert index['files'][prefix+'economy-samples.jsonl']['last'] == 120
        storage = json.loads(archive.read(prefix+'decisions-storage.json'))
        history = archive.read(prefix+'decisions.jsonl.gz')
        assert hashlib.sha256(gzip.decompress(history)).hexdigest() == storage['sha256']
    with zipfile.ZipFile(download(page,'zip')) as archive:
        assert archive.testzip() is None and archive.read(series+'/'+prefix+'decisions.jsonl.gz') == history
    page.click('#detail-tabs [data-tab=files]')
    page.click(f'[data-file="{prefix}decisions.jsonl.gz"]')
    assert download(page,'file-download').read_bytes() == history
    print('Проверены отчёты, архивы и исходный журнал', series, job, 1, 120, flush=True)


def stale_response(page, first, second):
    # Задерживаем ответ после отправки запроса и меняем карточку.
    for button, failure in [('copy-analysis',True), ('pack-analysis',False), ('economy-analysis',False)]:
        select(page, first)
        page.click('#analysis summary')
        pending, downloads = [], []
        pattern = {'copy-analysis':'**/api/analysis?*','pack-analysis':'**/api/analysis.zip?*',
                   'economy-analysis':'**/api/economy.zip?*'}[button]
        page.route(pattern, lambda route: pending.append(route))
        def listener(download):
            downloads.append(download)
        page.on('download', listener)
        with page.expect_request(pattern):
            page.click('#'+button)
        select(page, second)
        with page.expect_event('requestfinished', predicate=lambda r: r == pending[0].request):
            if failure:
                pending[0].fulfill(status=500, json={'error':'ОШИБКА ПРЕЖНЕЙ КАРТОЧКИ'})
            else:
                pending[0].continue_()
        page.evaluate('() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)))')
        assert not downloads and not page.text_content('#analysis-status')
        assert 'ПРЕЖНЕЙ' not in page.text_content('#storage')
        page.unroute(pattern)
        page.remove_listener('download', listener)


def fingerprints(root):
    return {f.relative_to(root):(f.stat().st_mtime_ns, hashlib.sha256(f.read_bytes()).hexdigest())
            for f in root.rglob('*') if f.is_file()}


def check(page, workspace):
    errors = []
    page.on('pageerror', lambda error: errors.append(str(error)))
    page.on('dialog', lambda dialog: dialog.accept())
    host = wait_host(workspace)
    page.goto(host['url'])
    first = start(page, workspace, 'Опыт А', 120)
    second = start(page, workspace, 'Опыт Б', 30)
    before = fingerprints(workspace/first)
    queue = workspace/'queue.json'
    saved = queue.stat().st_mtime_ns, queue.read_bytes()
    export(page, workspace, first)
    page.reload()
    export(page, workspace, first)
    stale_response(page, first, second)
    if not page.is_visible('#restart'):
        page.click('#lab-state summary')
    page.click('#restart')
    host = wait_host(workspace, host['instance'])
    page.wait_for_function('id=>window.labCatalog?.()?.verification?.instance===id', arg=host['instance'])
    assert page.url==host['url']
    export(page, workspace, first)
    assert before == fingerprints(workspace/first) and saved == (queue.stat().st_mtime_ns, queue.read_bytes())
    assert not errors, errors


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--chromium', default=os.environ.get('DELSK_CHROMIUM_PATH','/usr/bin/chromium'))
    args = parser.parse_args()
    root = args.output.resolve()/'lab'
    root.mkdir(parents=True, exist_ok=False)
    prepare(root)
    with subprocess.Popen([sys.executable, str(ROOT/'scripts/research_lab.py'), '--prepare',
                           '--port', '0', '--output', str(root)], env=dict(os.environ, BROWSER='true')) as process:
        try:
            with sync_playwright() as pw:
                browser = pw.chromium.launch(executable_path=args.chromium, args=['--no-sandbox','--disable-dev-shm-usage'])
                check(browser.new_page(permissions=['clipboard-read','clipboard-write']), root)
                browser.close()
        finally:
            active = running_host(root)
            if active:
                stop_host(root, active)
            process.wait(60)
