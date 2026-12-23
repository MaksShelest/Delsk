#!/usr/bin/env python3
"""E5.5. Форма, копия прежней серии и измерения в настоящем Chromium."""
import argparse
import json
import tempfile
import threading
import zipfile
from pathlib import Path

from playwright.sync_api import sync_playwright
from research_lab import Lab
from research_lab_server import make_server
from research_lab_launch import prepare

TRACT = 'scenarios/vnext/long-tract-v3.json'
FIRST = 'scenarios/vnext/long-tract-v1.json'
CURRENT = 'real-economy-v1-14'


def verify_statuses(page):
    # Проверяем отображение записанных значений независимо от частоты обновления DOM.
    def card(status, **values):
        return page.evaluate("""p=>{
            const node=document.createElement('div');
            node.innerHTML=performanceFacts({...p,heartbeatAt:new Date().toISOString()},{plan:buildCityPlan()});
            return node.textContent;
        }""", dict(version=3, status=status, tick=420, target=1000, **values))

    assert 'лимит Runner' in card('running', estimatedRemainingSeconds=16, budget=dict(remainingSeconds=10))
    profile=card('running',scale=dict(events=123,commands=45,postings=11,cache=dict(ledgerBytes=1048576,ledgerUncachedRows=0)),
                 phases={'state-hash':dict(milliseconds=1500)},gc=dict(pauseMs=100))
    assert 'Контрольные суммы 1,5' in profile and 'кэш проводок, МиБ 1' in profile and 'строк вне кэша 0' in profile
    assert 'Причина замедления неизвестна' in card('running')
    view=page.evaluate("""()=>{
        const root=document.createElement('div');
        showMeasurements(root,{inputs:[{actor:2,enterprise:123,item:'wire',input:0,waiting:1,importUnits:89}],
            treasury:{tax:2,net:6,residual:0},cycles:{completed:2,productive:1,unloaded:5,paid:71,opened:1,interrupted:0}});
        return [root.querySelectorAll('table').length,root.textContent];
    }""")
    assert view[0]==3 and all(k in view[1] for k in ('wire','89','К выдаче','Прервано','Расхождение'))
    rates = dict(ticksPerSecond30=12, ticksPerSecond60=11)
    assert '12,00 тик/с' in card('paused', beforePause=dict(tick=420, **rates))
    export = card('exporting', simulationSeconds=75, exportSeconds=98, **rates)
    assert '12,00 тик/с' in export and '11,00 тик/с' in export and '98 с' in export
    assert '0,00 тик/с' not in card('exporting', ticksPerSecond30=0, ticksPerSecond60=0)
    for status, label in [('running', 'Моделирование'), ('waiting-model', 'Ожидание модели'),
                          ('model-preflight', 'Подготовка'), ('checkpointing', 'Сохранение'),
                          ('failed', 'Ошибка'), ('completed', 'Завершён')]:
        assert label in card(status), status


def measure_run(page, lab, out):
    """Снимок живой карточки. После двух заполненных окон останавливаем короткую проверку."""
    page.click('#start-city')
    page.wait_for_selector('#live-progress')
    page.click('nav [data-page=queue]')
    page.wait_for_selector('#active-run .run-rates div:nth-child(2) strong:has-text("тик/с")', timeout=180000)
    assert 'Реалистичная экономика 1.14' in page.inner_text('#active-run')
    assert 'Длинный тракт' in page.inner_text('#active-run')
    assert 'Ограничение времени: выключено' in page.inner_text('#active-run')
    page.wait_for_selector('#active-run .speed-graph')
    page.locator('#active-run').screenshot(path=out/'lab-active.jpg', quality=92)
    page.click('#active-run [data-control=paused]')
    page.wait_for_selector('#active-run [data-control=running]')
    assert 'тик/с' in page.inner_text('#active-run .run-rates div:nth-child(2)')
    page.locator('#active-run').screenshot(path=out/'lab-paused.jpg', quality=92)
    page.once('dialog', lambda dialog: dialog.accept())
    page.click('#active-run [data-control=cancelled][data-job]')
    page.wait_for_selector('#active-run article', state='detached', timeout=150000)
    job = lab.series[0]['jobs'][0]
    assert job['status'] == 'cancelled'
    progress = json.loads((lab.workspace/job['result']/'run-progress.json').read_text(encoding='utf-8'))
    assert progress['simulationSeconds'] >= 60 and progress['exportSeconds'] > 0
    print('Проверка карточки прервана после тика', progress['tick'])


def check(page, lab, out, live):
    def plan():
        page.wait_for_selector('#start-city:enabled')
        return page.evaluate('buildCityPlan()')

    def fresh():
        page.click('nav [data-page=new]')
        page.click('[data-city-form]')
        data = plan()
        assert (data['scenario'], data['economy'], data['ticks']) == (TRACT, CURRENT, 10_000)
        assert page.input_value('#city-duration-unit') == '1' and 'economyName' not in data
        assert data['timeoutSeconds'] is None
        assert data['generations']=={str(i): 'V9' for i in range(1,5)}
        assert page.input_value('#generation-main')=='V9'
        assert page.inner_text('#industry-count').startswith('6 из 8')
        assert data['ordinaryDifficulty']=='Medium' and data['mode']=='algorithmic' and 'modelData' not in data
        assert data['electionPolicy']==dict(human='algorithmic',ballot='self',continueAfterVictory=True)
        assert page.get_attribute('#lab-state', 'data-ok')=='true'
        review = page.inner_text('#city-summary')
        for label in ['Длинный тракт · Версия 3 · 120 × 28', 'Реалистичная экономика 1.14', 'Актуальная',
                      '3 NPC', 'Алгоритмические', '42']:
            assert label in review, label

    page.wait_for_selector('#city-profile option', state='attached')
    fresh()
    page.screenshot(path=out/'lab-city.jpg', quality=89)
    if live:
        page.fill("#city-npcs", "6")
        page.fill("#city-ticks", "15000")
        measure_run(page, lab, out)
        return
    # Две параллельные работы занимают максимум оставшихся времён. Третья ждёт свободное место.
    assert page.evaluate("""() => {
      const job=n=>({status:'running',progress:{status:'running',activeSeconds:100-n,estimatedRemainingSeconds:n,heartbeatAt:new Date().toISOString()}});
      const s={id:'a',jobs:[job(20),job(80)]},q={series:[s],resources:{limits:{worlds:2}}};
      const pair=seriesEta(s,q);s.jobs.push({status:'queued'});
      const three=seriesEta(s,q);s.jobs[0].progress.status='paused';
      return [pair,three,seriesEta(s,q)];
    }""")==[80,120,None]
    page.click('#industry-options>summary')
    assert page.locator('#industry-list input:checked').count()==6
    assert page.locator('#industry-list input:disabled').count()==2
    assert not plan()['opening'].get('experimentalFullStart')
    page.fill('#advanced-price','2500')
    page.check('#support-all')
    assert plan()['opening']['experimentalFullStart'] and plan()['opening']['advancedBuildingPriceMinor']==250000
    assert page.evaluate('()=>setCityForm(buildCityPlan())')
    assert page.is_checked('#support-all') and page.input_value('#advanced-price')=='2500'
    page.uncheck('#support-all')
    page.select_option('#city-profile','real-economy-v1-11')
    assert plan()['economy']=='real-economy-v1-11' and 'movementSpeedMultiplier' not in plan()
    page.select_option('#city-profile','real-economy-v1-12')
    page.click('#city-motion summary')
    page.select_option('#city-speed','1.10')
    assert plan()['economy']=='real-economy-v1-12' and plan()['movementSpeedMultiplier']==1.1
    assert page.evaluate('()=>setCityForm(buildCityPlan())')
    assert page.input_value('#city-speed')=='1.10'
    original=plan()
    for arm in 'ABCD':
        path=Path(__file__).resolve().parents[1]/f'docs/research/e6-7-3/plans/{arm}.json'
        page.set_input_files('#city-import',path)
        page.wait_for_function("() => !document.getElementById('city-import').value")
        assert 'Загружен' in page.text_content('#city-import-status'),page.text_content('#city-import-status')
        expected=json.loads(path.read_bytes())
        assert plan()==dict(expected,id='city-economy',researchMode='scientific')
    page.evaluate('(p)=>setCityForm(p)',original)
    page.select_option('#city-speed','')
    page.select_option('#city-profile','real-economy-v1-11')
    assert page.locator('#industry-list input:checked').count()==6
    assert page.locator('#industry-list input:disabled').count()==2
    page.select_option('#city-profile','real-economy-v1-9')
    assert page.is_disabled('#start-city') and 'V6–V9' in page.inner_text('#city-risk')
    page.select_option('#generation-main','V5')
    page.click('#industry-all')
    assert 'advancedBuildingPriceMinor' not in plan()['opening']
    assert page.locator('#industry-list input:checked').count()==8
    assert 'Проволока' in page.inner_text('#industry-list')
    page.locator('#industry-options').screenshot(path=out/'industries.jpg',quality=92)
    page.click('#industry-base')
    assert plan()['opening']['industries']==['woodworking','food','dairy','materials']
    for _ in range(4):
        page.locator('#industry-list input:checked').first.uncheck()
    assert page.is_disabled('#start-city') and 'хотя бы' in page.inner_text('#industry-error')
    page.click('#industry-all')
    page.click('#industry-options>summary')
    page.fill('#city-npcs','7')
    assert set(plan()['generations'].values())=={'V5'} and len(plan()['generations'])==8
    page.select_option('#generation-main','V2P631')
    assert set(plan()['generations'].values())=={'V2P631'}
    page.select_option('#generation-main','V2R6311')
    page.locator('#group-general').screenshot(path=out/'defaults.jpg',quality=91)
    page.click('#group-actors>summary')
    page.click('#opening-options>summary')
    page.select_option('#opening-mode','balanced')
    page.click('#opening-preview')
    page.wait_for_selector('#opening-rows tr:nth-child(9)')
    assert len(set(page.locator('#opening-rows tr td:nth-child(2)').all_text_contents()[1:]))==8
    page.locator('#opening-options').screenshot(path=out/'balanced.jpg',quality=91)
    page.select_option('#opening-mode','manual')
    page.select_option('[data-assignment="1"]','electronics')
    page.select_option('[data-assignment="8"]','woodworking')
    assert plan()['opening']['frozen'][0]=='electronics'
    assert page.evaluate('()=>setCityForm(buildCityPlan())')
    assert page.input_value('[data-assignment="1"]')=='electronics'
    page.select_option('#opening-mode','economic')
    page.click('#opening-options>summary')
    page.click('#group-actors>summary')
    page.evaluate('()=>newCity()')
    fresh()
    assert page.locator('#city-profile option:not([hidden])').evaluate_all('opts=>opts.map(o=>o.value)')==[
        CURRENT, 'real-economy-v1-13', 'real-economy-v1-12', 'real-economy-v1-11', 'real-economy-v1-10', 'real-economy-v1-9','real-economy-v1-8','real-economy-v1-7','real-economy-v1-6','real-economy-v1-5','real-economy-v1-4','real-economy-v1-3','real-economy-v1-2','real-economy-v1-1','real-economy-v1','ordinary-current','custom']
    assert page.locator('#extra-profiles details').count()==3
    assert page.locator('#extra-profiles details[open]').count()==0
    assert 'Лесной край' in page.text_content('#extra-profiles')
    assert page.is_disabled('#extra-profiles [data-base=historical]')
    def counts():
        return page.locator('#city-summary dt').filter(has_text='Всего участников').evaluate("dt=>Array.from({length:5},()=>{const v=dt.nextElementSibling;dt=v.nextElementSibling;return v.textContent})")
    assert counts()==['4 (3 NPC и №1)','4','4','0','0']
    page.click('#machine-plan>summary')
    page.wait_for_selector('#machine-estimate:has-text("работников")')
    page.locator('#machine-plan').screenshot(path=out/'lab-machine.jpg', quality=89)
    page.click('#machine-plan>summary')
    page.click('#group-actors>summary')
    page.wait_for_selector('#city-comparison option[value=e62-pair]', state='attached')
    assert page.locator('#city-comparison option[value^="e62-"]').count()==4
    page.click('#all-entrepreneurs')
    assert plan()['generations']=={str(i):'V2' for i in range(1,5)}
    page.select_option('[data-generation="3"]','V1')
    versions=plan()['generations']
    assert page.input_value('#generation-main')=='' and 'Смешанный набор' in page.locator('#generation-main option:checked').inner_text()
    assert versions=={'1':'V2','2':'V2','3':'V1','4':'V2'}
    assert page.evaluate('async()=>{if(!setCityForm(buildCityPlan()))return false;await window.designLab.open();return true;}')
    assert plan()['generations']==versions
    runs=page.evaluate('window.designLab.runs()')
    page.check('#generation-pair')
    assert page.evaluate('window.designLab.runs()')==runs*2
    assert {'path':'npc.generation','values':['V1','V2']} in plan()['factors']
    assert page.evaluate('async()=>{if(!setCityForm(buildCityPlan()))return false;await window.designLab.open();return true;}')
    assert page.is_checked('#generation-pair')
    page.select_option('#generation-arms','planning')
    assert {'path':'npc.generation','values':['V2','V2P631']} in plan()['factors']
    assert page.evaluate('async()=>{if(!setCityForm(buildCityPlan()))return false;await window.designLab.open();return true;}')
    assert page.input_value('#generation-arms')=='planning'
    page.select_option('#generation-arms','recovery')
    assert {'path':'npc.generation','values':['V2','V2R6311']} in plan()['factors']
    assert page.evaluate('async()=>{if(!setCityForm(buildCityPlan()))return false;await window.designLab.open();return true;}')
    assert page.input_value('#generation-arms')=='recovery'
    page.select_option('#generation-arms','adaptive')
    assert {'path':'npc.generation','values':['V2R6311','V5']} in plan()['factors']
    page.select_option('#generation-arms','negotiator')
    assert {'path':'npc.generation','values':['V5','V6']} in plan()['factors']
    assert plan()['commerce']==dict(direct=True,preorders=True)
    page.select_option('#generation-arms','commerce')
    assert {'path':'npc.generation','values':['V6','V7']} in plan()['factors']
    page.select_option('#generation-arms','enterprise')
    assert {'path':'npc.generation','values':['V7','V8']} in plan()['factors']
    page.click('#all-enterprise')
    assert set(plan()['generations'].values())=={'V8'}
    page.select_option('[data-generation="2"]','V7')
    assert page.evaluate('()=>setCityForm(buildCityPlan())')
    assert plan()['generations']=={'1':'V8','2':'V7','3':'V8','4':'V8'}
    page.click('#all-commerce')
    assert set(plan()['generations'].values())=={'V7'}
    page.select_option('[data-generation="2"]','V6')
    assert page.evaluate('()=>setCityForm(buildCityPlan())')
    assert plan()['generations']=={'1':'V7','2':'V6','3':'V7','4':'V7'}
    page.click('#all-negotiators')
    page.uncheck('#commerce-preorders')
    assert set(plan()['generations'].values())=={'V6'}
    assert plan()['commerce']==dict(direct=True,preorders=False)
    assert page.evaluate('()=>setCityForm(buildCityPlan())')
    assert not page.is_checked('#commerce-preorders')
    page.check('#commerce-preorders')
    page.select_option('#generation-arms','classic')
    page.click('#all-adaptive')
    assert 'commerce' not in plan()
    page.select_option('[data-market="2"]','conservative')
    assert plan()['marketStyles']=={'2':'conservative'}
    assert page.evaluate('()=>setCityForm(buildCityPlan())')
    assert page.input_value('[data-market="2"]')=='conservative'
    page.click('#all-recovery')
    assert set(plan()['generations'].values())=={'V2R6311'}
    page.click('#all-planning')
    page.select_option('[data-generation="2"]','V2')
    page.select_option('[data-generation="3"]','V1')
    assert plan()['generations']=={'1':'V2P631','2':'V2','3':'V1','4':'V2P631'}
    assert page.evaluate('async()=>{if(!setCityForm(buildCityPlan()))return false;await window.designLab.open();return true;}')
    assert page.input_value('[data-generation="1"]')=='V2P631'
    page.select_option('[data-generation="4"]','V2R6311')
    assert page.evaluate('async()=>{if(!setCityForm(buildCityPlan()))return false;await window.designLab.open();return true;}')
    assert plan()['generations']=={'1':'V2P631','2':'V2','3':'V1','4':'V2R6311'}
    page.click('#all-classic')
    assert not plan().get('generations') and not page.is_checked('#generation-pair')
    page.locator('#group-actors').screenshot(path=out/'lab-people.jpg', quality=89)
    page.click('#opening-options>summary')
    page.click('#opening-preview')
    page.wait_for_selector('#opening-rows tr:nth-child(5)')
    page.locator('#opening-options').screenshot(path=out/'lab-opening.jpg', quality=92)
    page.click('#opening-freeze')
    assert len(plan()['opening']['frozen']) == 4
    page.wait_for_selector('#opening-rows tr:nth-child(5)')
    page.click('#opening-freeze')
    page.click('#opening-options>summary')
    page.click('#first-person>summary')
    for i in [0,1]:
        page.click(f'#actor-editor details[data-member="{i}"]>summary')
    assert page.locator('#actor-editor details.person[open]').count()==2
    page.fill('#actor-editor [data-member="0"] [data-find]', 'Резерв')
    page.wait_for_selector('#actor-editor [data-member="0"] [data-group][open] .items')
    assert page.locator('#actor-editor details.person[open]').count()==2
    page.select_option('#city-human', 'ballot-only')
    assert plan()['electionPolicy']['human']=='ballot-only' and counts()[1:]==['3','3','0','1']
    page.click('#group-actors>summary')
    page.click('#group-economy>summary')
    page.wait_for_selector('#city-comparison option[value=e564-tech]',state='attached')
    assert page.locator('#city-comparison option[value^="e564-"]').count()==8
    assert page.locator('#city-comparison option[value^="e60-"]').count()==6
    for group in ('Население и занятость','Потребление населения'):
        page.locator('#balance-editor [data-group="'+group+'"]>summary').click()
    consumption=page.locator('#balance-editor [data-group="Потребление населения"]')
    consumption.locator('input[type=number]').first.wait_for()
    consumption.screenshot(path=out/'lab-consumption.jpg',quality=92)
    page.select_option('#city-profile','custom')
    assert plan()['economy']==CURRENT and plan()['economyName']=='Пользовательская экономика'
    page.click('#personal-profiles [data-personal]')
    assert plan()['economyName']=='Моя экономика'
    page.locator('#extra-profiles details').nth(1).locator('summary').click()
    page.click('#extra-profiles [data-base=ordinary-e2-cycle-150]')
    assert plan()['economy']=='ordinary-e2-cycle-150'
    page.click('#group-economy>summary')
    fresh()
    verify_statuses(page)
    lines = page.evaluate("""() => {
        const node=document.createElement('div');
        node.innerHTML=actorProduction({units:null, enterprises:[
            {id:8, level:2, workshops:[
                {id:8, recipeId:'wood', reasonCode:'UserPaused', staff:0, completedBatches:3},
                {id:9, recipeId:'plank', reasonCode:'Working', staff:5, completedBatches:7}]},
            {id:11, level:1, recipeId:'legacy', staff:2, completedBatches:11}
        ]});
        return [...node.querySelectorAll('tbody tr')].map(tr=>[...tr.cells].map(td=>td.textContent));
    }""")
    assert [r[-1] for r in lines]==['3','7','10','11'] and lines[2][4]=='5'
    page.wait_for_selector('#city-comparison option[value=e55-versions]', state='attached')
    plans = page.evaluate("labCatalog().city.comparisons.filter(p=>p.id.startsWith('e55-'))")
    assert len(plans) == 17
    for template in plans:
        assert template['electionPolicy']['human']=='ballot-only'
        previous = plan()
        page.select_option('#city-comparison', template['id'])
        assert plan()==previous and 'При применении изменятся' in page.inner_text('#city-guide')
        if template['id']=='e55-road':
            page.locator('#group-general').screenshot(path=out/'lab-plan.jpg', quality=89)
        page.click('#apply-plan')
        assert plan() == dict(template, id='city-economy', researchMode='scientific'), template['id']
        assert 'Как читать результат' in page.inner_text('#city-guide')
        assert not page.is_disabled('#start-city'), (template['id'], page.inner_text('#design-error'))
        if template['id'] == 'e55-road':
            assert page.locator('#axes input:checked').count() == 4
            page.locator('#axes input[value=Highway]').uncheck()
            assert plan()['factors'][0]['values'] == ['Dirt','OldRoad','Improved']
            page.locator('#axes input[value=Highway]').check()
            page.locator('#axes button').click()
            page.click('#compare-road')
            assert plan()['factors'][0]['values'] == ['Dirt','OldRoad','Improved','Highway']
            page.locator('#group-factors').screenshot(path=out/'lab-surfaces.jpg', quality=89)
        if template['id'] == 'e55-consumption':
            page.screenshot(path=out/'lab-consumption.jpg', quality=89)
    for template in ('standard', 'industry', 'transport', 'sectors', 'competition', 'versions', 'labor'):
        page.select_option('#city-comparison', 'e54-'+template)
        page.click('#apply-plan')
        page.wait_for_function("() => !document.querySelector('#start-city').disabled")
        selected = plan()
        original = page.evaluate('id => labCatalog().city.comparisons.find(p=>p.id===id)', 'e54-'+template)
        assert selected == dict(original, id='city-economy', researchMode='scientific'), selected
        if template == 'competition':
            assert '6 / 10 NPC' in page.inner_text('#city-summary')
        elif template in ('transport', 'labor'):
            count = 1+sum(len(f['values'])-1 for f in selected['factors'])
            assert page.evaluate('designLab.runs()') == count
    for index, values in enumerate(('8,12,16', '4,5,6', '30,60,90', '120,180,360')):
        page.locator('#axes input').nth(index).fill(values)
    assert 'изменено вручную' in page.inner_text('#applied-plan')
    assert plan()['factors'][0]['values'] == [8, 12, 16]
    assert page.evaluate('designLab.runs()') == 9
    page.uncheck('#single-changes')
    assert page.is_disabled('#start-city')  # 3×3×3×3 превышает 64 комбинации.
    page.check('#single-changes')
    assert plan()['design']['oneAtATime']
    page.locator('#group-factors').screenshot(path=out/'lab-factors.jpg', quality=89)
    fresh()
    for ticks in [1000, 5000, 10000, 20000, 50000, 100000]:
        page.click(f'[data-ticks="{ticks}"]')
        assert plan()['ticks'] == ticks
    if not page.locator('#group-record').evaluate('d=>d.open'):
        page.click('#group-record>summary')
    page.check('#limit-enabled')
    page.fill('#limit-minutes','2')
    page.fill('#city-limit','17')
    for ticks in [1, 10001, 1000000]:
        page.fill('#city-ticks', str(ticks))
        for unit in ['seconds', '60', '3600', '1']:
            page.select_option('#city-duration-unit', unit)
            data = plan()
            assert (data['ticks'], data['timeoutSeconds']) == (ticks, 137)
            assert page.locator('#city-duration').evaluate('input => input.validity.valid')
    page.select_option('#city-duration-unit', '60')
    page.fill('#city-duration', '20')
    assert plan()['ticks'] == 1200
    fresh()
    page.click('#group-general>summary')
    page.click('#group-map>summary')
    page.click('#city-preview summary')
    assert '11 участников' in page.inner_text('#city-geography')
    assert page.get_attribute('#city-projection', 'data-map') == 'long_tract_v3'
    page.screenshot(path=out/'lab-map.jpg', quality=89)
    page.set_viewport_size(dict(width=360, height=800))
    assert page.evaluate('document.documentElement.scrollWidth') == 360
    page.set_viewport_size(dict(width=1400, height=940))
    page.click('#group-general>summary')
    page.select_option('#city-comparison', 'real-b')
    page.click('#apply-plan')
    assert plan()['scenario'] == FIRST and plan()['economy'] == 'ordinary-current'
    assert 'Историческая версия экономики' in page.inner_text('#city-summary')
    page.click('#group-economy>summary')
    page.select_option('#city-profile', 'real-economy-v1-1')
    assert 'Реалистичная экономика 1.1' in page.inner_text('#city-summary')
    assert plan()['economy'] == 'real-economy-v1-1'
    page.select_option('#city-profile', 'real-economy-v1')
    assert 'Реалистичная экономика 1.0' in page.inner_text('#city-summary')
    assert plan()['economy'] == 'real-economy-v1'
    page.select_option('#balance-editor [data-load]', label='Моя экономика')
    saved = plan()
    assert saved['economyName'] == 'Моя экономика' and saved['economy'] == 'ordinary-current'
    assert 'Моя экономика' in page.inner_text('#city-summary')
    page.click('#queue-city')
    page.click('#queue-list [data-open]')
    page.click('#detail-actions summary')
    page.click('#duplicate')
    assert plan() == saved == lab.series[0]['plan']
    fresh()
    page.click('#group-model>summary')
    # Внешнего сервера модели и запросов inference в этой проверке нет.
    page.route('**/api/models', lambda route: route.fulfill(json={'models': []}))
    page.select_option('#city-management', 'hybrid')
    page.select_option('#city-provider', 'ollama')
    page.fill('#city-model', 'local-test:4b')
    page.click('#city-model-settings details>summary')
    page.fill('#city-model-timeout', '37')
    assert plan()['modelData']['runtime']['timeoutMilliseconds']==37000
    assert plan()['timeoutSeconds'] is None
    if not page.locator('#group-record').evaluate('d=>d.open'):
        page.click('#group-record>summary')
    page.check('#limit-enabled')
    assert plan()['modelData']['runtime']['timeoutMilliseconds']==37000 and plan()['timeoutSeconds']>0
    page.fill('#city-endpoint', 'http://127.0.0.1:19090/?token=private')
    review = page.inner_text('#city-summary')
    assert 'Гибридные' in review and 'local-test:4b' in review and 'private' not in review
    page.click('nav [data-page=new]')
    page.click('[data-science-form]')
    page.click('#science-next')
    page.click('#science-next')
    assert page.input_value('#science-profile') == CURRENT
    assert '120 × 28' in page.inner_text('#science-world')
    page.select_option('#science-profile', 'ordinary-current')
    assert 'Историческая версия экономики' in page.inner_text('#science-world')
    assert page.input_value('#science-map') == TRACT and page.input_value('#science-ticks') == '10000'

    page.click('nav [data-page=new]')
    page.click('#show-advanced')
    page.click('#setup-tabs [data-tab=economy]')
    page.once('dialog', lambda dialog: dialog.accept('Мой расширенный профиль'))
    page.click('#save-economy')
    page.wait_for_selector('#profiles [data-load-profile]', state='attached')
    assert page.evaluate('formPlan().economyName') == 'Мой расширенный профиль'

    # Файлы формы обновились, но прежний процесс Python ещё работает с каталогом E5.2.
    old = page.evaluate('labCatalog()')
    old.pop('verification')
    old['hostStale'] = True
    old['city']['profiles'] = [dict(p,status='current') if p['key']=='real-economy-v1-1' else p
                               for p in old['city']['profiles'] if p.get('choice',0) <= 2]
    old['city']['plan']['economy'] = 'real-economy-v1-1'
    page.route('**/api/catalog', lambda route: route.fulfill(json=old))
    page.reload()
    page.click('nav [data-page=new]')
    page.wait_for_selector('#city-update')
    assert page.is_disabled('[data-city-form]')
    assert 'Актуальная' not in page.inner_text('#host-version')
    assert 'актуальная' not in page.text_content('#city-profile').lower()
    page.click('nav [data-page=queue]')
    page.wait_for_selector('#queue-list [data-open]')


def check_history(page, lab, out):
    """Только готовая пара из check_research_lab_city.py --versions. Отдельно проверяем браузерные загрузки."""
    series = next(s for s in lab.series if s['plan']['id'] == 'e55-versions')
    job = next(j for j in series['jobs'] if j['factors']['profile'] == 'real-economy-v1-3' and j['status'] == 'succeeded')
    page.click('nav [data-page=catalog]')
    page.wait_for_selector('input[name=series]')
    page.evaluate('([id,job])=>window.openStudy(id,job)', [series['id'],job['id']])
    def section(title):
        return page.locator('#economy-report summary:has-text("'+title+'")')
    page.wait_for_selector('#economy-report summary:has-text("Расчёты за товары")')
    for title in ('Расчёты за товары', 'Денежный баланс', 'Бюджет жителей', 'Питание и социальная помощь'):
        if not section(title).evaluate('s=>s.parentElement.open'):
            section(title).click()
    section('Расчёты за товары').evaluate('s=>s.scrollIntoView({block:"start"})')
    page.screenshot(path=out/'lab-turnover.jpg', quality=92)
    page.select_option('#chart-metric', 'resident_spent_minor')
    page.click('#chart-load')
    page.wait_for_selector('#chart-note:has-text("economy-diagnostics.json")')
    if not page.locator('#analysis').evaluate('d=>d.open'):
        page.click('#analysis>summary')
    page.click('#copy-analysis')
    page.wait_for_selector('#analysis-status:has-text("Отчёт скопирован")')
    text = page.evaluate('navigator.clipboard.readText()')
    assert all(t in text for t in ('Расчёты за товары', 'Денежный баланс', 'Бюджет жителей'))
    def contents(markdown):
        # Идентификатор и время формируются отдельно при каждом запросе.
        return [s for s in markdown.splitlines() if not s.startswith('Формат 1 · снимок ')]
    with page.expect_download() as save:
        page.click('#save-analysis')
    assert save.value.suggested_filename.endswith('.md')
    assert contents(save.value.path().read_text(encoding='utf-8-sig')) == contents(text)
    with page.expect_download() as package:
        page.click('#pack-analysis')
    assert package.value.suggested_filename.endswith('.zip')
    with zipfile.ZipFile(package.value.path()) as archive:
        manifest = json.loads(archive.read('manifest.json'))
        assert not archive.testzip() and not manifest['incomplete']
        assert contents(archive.read('report.md').decode()) == contents(text)
        print('Завершённая попытка', job['id'], '· символов Markdown', len(text), '· файлов', len(manifest['files']))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--chromium', required=True)
    parser.add_argument('--live', action='store_true', help='Запустить настоящий мир и проверить обе скорости')
    parser.add_argument('--history', type=Path, help='Путь к versions после проверки --versions')
    args = parser.parse_args()
    if args.history and (args.live or not (args.history/'queue.json').is_file()):
        parser.error('Для проверки истории нужна готовая очередь без ключа --live')
    args.output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as work, sync_playwright() as pw:
        if not args.history:
            prepare(Path(work))
        lab = Lab(args.history.resolve() if args.history else Path(work), interactive=True)
        if not args.history:
            lab.views.save_profile(dict(kind='balance', name='Моя экономика',
                                        value=dict(profile='ordinary-current', changes={})))
        server = make_server(lab, 0)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        try:
            browser = pw.chromium.launch(executable_path=args.chromium)
            page = browser.new_page(viewport=dict(width=1400, height=940), permissions=['clipboard-read','clipboard-write'])
            errors = []
            page.on('pageerror', lambda error: errors.append(str(error)))
            page.set_default_timeout(60000)
            page.goto(f'http://127.0.0.1:{server.server_port}/')
            assert not errors, errors
            if args.history:
                check_history(page, lab, args.output)
            else:
                check(page, lab, args.output, args.live)
            assert not errors, errors
            print('Chromium', browser.version, '· проверка формы пройдена')
            browser.close()
        finally:
            server.shutdown()
            server.server_close()
            if lab.thread and lab.thread.is_alive():
                lab.request_stop()
                if lab.thread:
                    lab.thread.join(120)


if __name__ == '__main__':
    main()
