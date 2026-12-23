"""Приёмка закреплений и восстановления экспорта в Chromium без длинного запуска."""
import argparse
from contextlib import contextmanager
import json
from pathlib import Path
import shutil
import tempfile
import threading
import zipfile

from playwright.sync_api import expect, sync_playwright
from research_lab import Lab
from research_lab_server import make_server
from research_lab_launch import ROOT, prepare
from check_research_results import start, select


@contextmanager
def serve(root, page):
    lab = Lab(root, interactive=True)
    server = make_server(lab, 0)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    try:
        page.goto(f'http://127.0.0.1:{server.server_port}/')
        page.click('nav [data-page=new]')
        page.click('[data-city-form]')
        page.wait_for_selector('#start-city:enabled')
        page.wait_for_selector('#quick-add:enabled')
        yield lab, server.server_port
    finally:
        lab.request_stop()
        if lab.thread:
            lab.thread.join(120)
        server.shutdown()
        server.server_close()


def exercise(page, output):
    def plan():
        return page.evaluate('buildCityPlan()')

    def pin(query, label):
        page.click('#quick-add')
        page.fill('#quick-search',query)
        page.locator('#quick-list button').filter(has_text=label).first.click()

    def keys():
        return page.locator('[data-quick]').evaluate_all('rows=>rows.map(r=>r.dataset.quick)')

    def control(key):
        return page.locator(f'[data-quick="{key}"] :is(select,input)')

    speed='id:city-speed'
    interval='npc:10:decisionIntervalTicks'
    tax='balance:rules.industry.city.incomeTax'
    assert not keys()
    page.set_input_files('#city-import',ROOT/'docs/research/e6-7-4/plans/C.json')
    expect(page.locator('#city-import-status')).to_contain_text('Загружен')
    before=plan()
    assert before['ordinaryNpcCount']==9 and before['movementSpeedMultiplier']==1 and before['ticks']==60000
    # Сразу после открытия нового города прежний каталог ещё не заменён.
    # Удерживаем ответ до выбора файла, чтобы явно проверить этот порядок.
    pending=[]
    page.route('**/api/design?*',lambda route:pending.append(route),times=1)
    page.click('nav [data-page=new]')
    with page.expect_request('**/api/design?*'):
        page.click('[data-city-form]')
    page.set_input_files('#city-import',ROOT/'docs/research/e6-7-4/plans/C.json')
    expect(page.locator('#city-import-status')).to_contain_text('Чтение плана')
    assert len(pending)==1
    pending[0].continue_()
    expect(page.locator('#city-import-status')).to_contain_text('Загружен')
    assert plan()==before
    page.click('#city-motion summary')
    page.click('[data-pin="id:city-speed"]')
    expect(control(speed)).to_have_value('1.00')
    pin('интервал решений','NPC 10 · Интервал решений')
    pin('налог на заработок','Налог на заработок')
    assert keys()==[speed,interval,tax],keys()
    assert plan()==before
    page.click('[data-pin="id:city-seed"]')
    assert keys()==[speed,interval,tax]
    page.click('#quick-close')
    page.click('[data-pin="id:city-seed"]')
    page.locator('#quick-list button').last.click()
    assert keys()==[speed,interval,'id:city-seed']
    page.locator('[data-quick="id:city-seed"] .quick-tools button').first.click()
    assert keys()==[speed,'id:city-seed',interval]
    page.locator('[data-quick="id:city-seed"] .quick-tools button').last.click()
    pin('налог на заработок','Налог на заработок')
    control(speed).select_option('1.10')
    expect(page.locator('#city-speed')).to_have_value('1.10')
    assert plan()['movementSpeedMultiplier']==1.1
    expect(page.locator('#launch-actual')).to_contain_text('×1.10')
    page.select_option('#city-speed','0.95')
    expect(control(speed)).to_have_value('0.95')
    control(interval).fill('9')
    assert plan()['design']['actors'][8]['settings']['decisionIntervalTicks']==9
    assert all('decisionIntervalTicks' not in a['settings'] for a in plan()['design']['actors'][:8])
    control(interval).fill('0')
    expect(page.locator('#start-city')).to_be_disabled()
    control(interval).fill('9')
    control(tax).fill('11')
    assert plan()['design']['economy']['rules.industry.city.incomeTax']==11
    page.locator(f'[data-quick="{tax}"] .quick-link').click()
    actual=page.locator('[data-path="rules.industry.city.incomeTax"] [data-value]')
    expect(actual).to_have_value('11')
    actual.fill('12')
    expect(control(tax)).to_have_value('12')
    page.locator('#quick').screenshot(path=output/'quick.png')
    page.fill('#city-npcs','3')
    expect(page.locator(f'[data-quick="{interval}"]')).to_contain_text('Недоступно')
    page.fill('#city-npcs','9')
    expect(control(interval)).to_have_value('9')
    page.select_option('#city-profile','real-economy-v1-10')
    expect(page.locator(f'[data-quick="{tax}"]')).to_contain_text('Недоступно')
    page.select_option('#city-map','scenarios/vnext/long-tract-v1.json')
    page.once('dialog',lambda dialog:dialog.accept())
    page.click('#city-reset')
    page.wait_for_selector('#start-city:enabled')
    assert keys()==[speed,interval,tax]
    page.set_input_files('#city-import',ROOT/'docs/research/e6-7-4/plans/C.json')
    expect(control(speed)).to_have_value('1.00')
    page.wait_for_selector('#start-city:enabled')
    assert plan()==before
    page.click('#group-actors>summary')
    page.locator('[data-generation="3"]').evaluate('e=>{e.value="V7";e.dispatchEvent(new Event("change",{bubbles:true}));}')
    assert plan()['generations']['3']=='V7'
    expect(page.locator('#launch-actual')).to_contain_text('V7 × 1')
    expect(page.locator('#launch-actual')).to_contain_text('V8 × 9')
    return keys()


def lifecycle(page, lab, series, output):
    select(page,series)
    page.click('#analysis summary')
    engine=lab.exports
    original=engine.process
    entered=threading.Event()
    release=threading.Event()
    def delayed(task):
        entered.set()
        release.wait(25)
        if task['state']=='working':
            original(task)
    engine.process=delayed
    try:
        page.click('#rebuild-analysis')
        assert entered.wait(5)
        page.wait_for_selector('#export-progress')
        assert page.get_attribute('#export-progress','value') is None
        uid=engine.running
        page.click('nav [data-page=overview]')
        page.reload()
        select(page,series)
        page.click('#analysis summary')
        page.wait_for_selector('#export-progress')
        assert engine.running==uid
        page.locator('#analysis').screenshot(path=output/'working.png')
        page.click('#export-cancel')
        expect(page.locator('#export-progress')).to_be_hidden()
        assert engine.tasks[uid]['state']=='cancelled'
    finally:
        release.set()
        engine.process=original
    page.route('**/api/exports',lambda route:route.abort(),times=1)
    page.click('#economy-analysis')
    page.wait_for_selector('#export-retry')
    assert not page.is_disabled('#economy-analysis')
    with page.expect_download() as downloaded:
        page.click('#export-retry')
    with zipfile.ZipFile(downloaded.value.path()) as z:
        assert not z.testzip() and 'analysis.json' in z.namelist()
    with page.expect_download() as diagnostic:
        page.click('#export-diagnostic')
    data=json.loads(diagnostic.value.path().read_bytes())
    assert data['transfers'][-1]['ok'] and data['transfers'][-1]['bytes']>0
    page.locator('#analysis').screenshot(path=output/'ready.png')


def pause_and_finish(page,lab,output):
    # Ровно один короткий мир. Длинный план служит только входом формы.
    page.click('nav [data-page=new]')
    page.click('[data-city-form]')
    page.set_input_files('#city-import',ROOT/'docs/research/e6-7-4/plans/C.json')
    expect(page.locator('#city-import-status')).to_contain_text('Загружен')
    page.fill('#city-ticks','600')
    page.locator('#city-recovery-interval').evaluate("el=>{el.value='200';el.dispatchEvent(new Event('input',{bubbles:true}));}")
    page.select_option('[data-quick="id:city-speed"] select','1.10')
    p=page.evaluate('buildCityPlan()')
    assert p['ticks']==600 and p['movementSpeedMultiplier']==1.1 and p['checkpointInterval']==200
    page.click('#start-city')
    page.wait_for_function("()=>page==='detail'&&currentJob()?.progress?.tick>30",timeout=90000)
    expect(page.locator('#series-bytes')).to_contain_text('×1.10')
    page.click('.attempt-toolbar [data-control=paused]')
    page.wait_for_function("()=>currentJob()?.progress?.status==='paused'",timeout=30000)
    boundary=page.evaluate('currentJob().progress.tick')
    page.click('#analysis summary')
    def archive():
        with page.expect_download(timeout=60000) as received:
            page.click('#economy-analysis')
        with zipfile.ZipFile(received.value.path()) as z:
            assert not z.testzip()
            return json.loads(z.read('manifest.json'))
    partial=archive()
    assert partial['tick']==boundary and partial['incomplete']
    page.click('.attempt-toolbar [data-control=running]')
    page.wait_for_function("()=>currentJob()?.status==='succeeded'",timeout=120000)
    expect(page.locator('#export-hint')).to_contain_text('Готово · t600',timeout=30000)
    final=archive()
    assert final['tick']==600 and not final['incomplete']
    series=page.evaluate('currentSeries()')
    run=lab.workspace/series['jobs'][0]['result']
    resolved=json.loads((run/'resolved-settings.json').read_bytes())
    assert resolved['movementSpeedMultiplier']==1.1 and resolved['horizon']==600
    tasks=lab.exports.status(dict(id=series['id'],job=series['jobs'][0]['id'],attempt=1))['jobs']
    assert tasks[0]['auto'] and tasks[0]['tick']==600 and tasks[0]['uid']!=tasks[1]['uid']
    page.locator('#analysis').screenshot(path=output/'live.png')
    print('Пауза',boundary,'финал',final['tick'],'×',resolved['movementSpeedMultiplier'])


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('--history',type=Path,help='Копия короткой серии из check_research_results')
    parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--live',action='store_true',help='Дополнительно запустить 600 тиков с паузой')
    parser.add_argument('--chromium',default='/usr/bin/chromium')
    args=parser.parse_args()
    args.output.mkdir(exist_ok=True,parents=True)
    with tempfile.TemporaryDirectory() as work, sync_playwright() as pw:
        root=Path(work)
        if args.history:
            shutil.copytree(args.history,root,dirs_exist_ok=True,ignore=shutil.ignore_patterns(
                '.analysis-cache-v1','research-options.local.json','host.json'))
        prepare(root)
        errors=[]
        browser=pw.chromium.launch(executable_path=args.chromium)
        page=browser.new_page(viewport=dict(width=1400,height=920))
        page.on('pageerror',lambda e: errors.append(str(e)))
        page.set_default_timeout(12000)
        try:
            with serve(root,page) as (lab,first):
                keys=exercise(page,args.output)
            with serve(root,page) as (lab,second):
                assert first!=second
                assert keys==page.locator('[data-quick]').evaluate_all('rows=>rows.map(r=>r.dataset.quick)')
                series=lab.series[0]['id'] if args.history else start(page,root,'Проверка экспорта',120)
                lifecycle(page,lab,series,args.output)
                if args.live:
                    pause_and_finish(page,lab,args.output)
                assert not errors,errors
                print('Chromium',browser.version,'· закрепления, импорт C, смена порта и повторное подключение проверены')
        except Exception:
            print('Ошибки страницы',errors[:3], page.text_content('#city-import-status'),page.text_content('#design-error'))
            page.screenshot(path=args.output/'failure.png')
            raise
        finally:
            browser.close()


if __name__=='__main__':
    main()
