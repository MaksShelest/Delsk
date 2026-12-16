#!/usr/bin/env python3
"""Final presentation/validation smoke over an already completed real workspace.
Author: Шелестов Максим Евгеньевич.
"""
import argparse
from pathlib import Path
import threading
from playwright.sync_api import sync_playwright
from research_lab import Lab,write
from research_lab_server import make_server
from research_lab_launch import prepare
p=argparse.ArgumentParser();p.add_argument('--workspace',type=Path,required=True);p.add_argument('--output',type=Path,required=True);p.add_argument('--chromium',required=True);a=p.parse_args()
out=a.output.resolve();out.mkdir(parents=True,exist_ok=True)
prepare(a.workspace.resolve())
lab=Lab(a.workspace);before=len(lab.series);assert before
server=make_server(lab,0);thread=threading.Thread(target=server.serve_forever,daemon=True);thread.start()
errors=[]
try:
    with sync_playwright() as pw:
        browser=pw.chromium.launch(executable_path=a.chromium,headless=True,args=['--no-sandbox','--disable-dev-shm-usage'])
        page=browser.new_page(viewport=dict(width=1440,height=1000))
        page.on('pageerror',lambda e:errors.append(str(e)))
        page.goto(f'http://127.0.0.1:{server.server_port}/')
        page.wait_for_function("()=>document.getElementById('plan').value.length>0")
        rejected=page.evaluate("""()=>{
            const result=[];
            for(const text of ['{"id":"a","id":"b"}','{"nested":{"key":1,"key":2}}','{"seed":18446744073709551615}']){
                try{parsePlan(text);result.push(false);}catch(e){result.push(true);}
            }
            return result;
        }""")
        assert rejected==[True,True,True]
        page.locator('nav [data-page=catalog]').click()
        page.locator('input[name=series]').first.check()
        page.locator('#compare').click()
        page.wait_for_function("()=>document.getElementById('comparison').textContent.includes('Капитал, монеты')")
        assert 'МБ' in page.locator('#catalog').inner_text()
        page.screenshot(path=str(out/'catalog.png'),full_page=True)
        page.locator('nav [data-page=new]').click()
        assert page.locator('#city-form').is_hidden()
        page.locator('[data-city-form]').click()
        assert page.locator('#city-duration-unit').input_value() == '1'
        assert page.locator('#city-ticks').input_value() == '10000'
        page.locator('#city-duration-unit').select_option('60')
        page.locator('#city-duration').fill('20')
        assert page.locator('#city-ticks').input_value() == '1200'
        page.locator('#city-duration-unit').select_option('1')
        assert page.locator('#city-duration').input_value() == '1200'
        page.set_viewport_size(dict(width=360,height=800))
        assert page.evaluate('document.documentElement.scrollWidth<=innerWidth')
        page.set_viewport_size(dict(width=1440,height=1000))
        page.locator('#show-advanced').click()
        page.locator('#mode').select_option('hybrid');page.locator('#run').click()
        page.wait_for_function("()=>document.getElementById('error').textContent.includes('Выберите профиль')")
        page.locator('#mode').select_option('algorithmic')
        page.locator('#seeds').fill('42,');page.locator('#run').click()
        page.wait_for_function("()=>document.getElementById('error').textContent.includes('каждый seed')")
        page.locator('#seeds').fill('42')
        page.locator('#setup-tabs [data-tab=economy]').click()
        page.locator('[data-economy="npc.maximumWageMinor"]').fill('10001')
        page.locator('[data-economy="npc.maximumWageMinor"]').press('Tab')
        page.locator('#run').click()
        page.wait_for_function("()=>document.getElementById('error').textContent.includes('Runner rejected')",timeout=60000)
        assert len(lab.series)==before
        page.locator('[data-economy="npc.maximumWageMinor"]').fill('50')
        page.locator('[data-economy="npc.maximumWageMinor"]').press('Tab')
        page.locator('#error').evaluate('(e)=>e.hidden=true')
        page.locator('#setup-tabs [data-tab=basic]').click()
        page.screenshot(path=str(out/'new-experiment.png'),full_page=True)
        page.locator('nav [data-page=catalog]').click()
        page.locator('#catalog [data-open]').first.click()
        page.locator('#detail-tabs [data-tab=world]').click()
        page.locator('#world-point option[value="600"]').wait_for(state='attached')
        with page.expect_response(lambda r:'/api/world?' in r.url and 'tick=600' in r.url) as world:
            page.locator('#world-point').select_option('600')
        assert world.value.json().get('tick')==600,world.value.json().get('error')
        page.wait_for_function("()=>document.getElementById('frame-hash').textContent.startsWith('t600 ')")
        page.screenshot(path=str(out/'world.png'),full_page=True)
        page.locator('#detail-tabs [data-tab=analysis]').click()
        with page.expect_response(lambda r:'/api/chart?' in r.url and 'metric=capital_minor' in r.url) as capital:
            page.locator('#chart-metric').select_option('capital_minor')
        assert capital.value.json()['rows']
        page.locator('#chart-first').fill('200');page.locator('#chart-last').fill('400')
        with page.expect_response(lambda r:'/api/chart?' in r.url and 'first=200' in r.url) as range_request:
            page.locator('#chart-last').press('Enter')
        points=range_request.value.json()['rows']
        assert points and all(200<=int(row['tick'])<=400 for row in points)
        page.wait_for_function("()=>document.getElementById('chart').getAttribute('aria-label').includes('200–400')")
        page.locator('#chart').screenshot(path=str(out/'capital-200-400.png'))
        with page.expect_response(lambda r:'/api/chart?' in r.url and 'first=0' in r.url):
            page.locator('#economy-time-chart [data-chart-reset]').click()
        page.locator('#detail-tabs [data-tab=npc]').click()
        cards=page.locator('#npc-report [data-actor-card]')
        for index in range(cards.count()):
            cards.nth(index).click()
            page.locator('#actor-chart-note').wait_for()
            assert page.locator('#actor-card h2').inner_text().startswith('Участник ')
        for tab,metric in [('finance','income_minor'),('production','participant_output'),('labor','headcount')]:
            with page.expect_response(lambda r:'/api/chart?' in r.url and 'metric='+metric in r.url) as result:
                page.locator(f'[data-actor-tab={tab}]').click()
            assert result.value.json()['rows'],metric
            if tab=='production':
                page.wait_for_function("()=>document.getElementById('actor-chart-note').textContent.includes('Источник')")
                page.locator('#actor-chart').screenshot(path=str(out/'participant-production.png'))
        page.locator('#actor-compare').select_option(index=1)
        page.locator('#actor-comparison table').wait_for()
        page.locator('#actor-tick').select_option('600')
        page.wait_for_function("()=>document.getElementById('actor-content').textContent.includes('t600')")
        page.locator('[data-actor-tab=model]').click()
        page.wait_for_function("()=>document.getElementById('actor-chart-note').textContent.includes('нет записанных данных')")
        page.set_viewport_size(dict(width=640,height=900))
        assert page.evaluate('document.documentElement.scrollWidth<=innerWidth')
        page.screenshot(path=str(out/'narrow.png'),full_page=True)
        assert not errors,errors
        browser.close()
    write(out/'gate.json',dict(status='succeeded',comparisonUi=True,diskSize=True,missingModelRejected=True,
        invalidSeedRejected=True,realCoreValidationRejected=True,noInvalidSeriesPublished=True,
        finalFrameVisible=True,narrow640=True,duplicateAndUnsafeJsonRejected=True,browserErrors=errors,
        capitalRange200To400=True,intervalReset=True,participantMetrics=True,comparison=True,historicalAssets=True))
    print('Final workspace views/validation gate passed')
finally:
    server.shutdown();server.server_close();thread.join(5)
