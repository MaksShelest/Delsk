"""E6.9. Проверка реальной формы Lab, перезагрузки плана и выхода Runner."""
import argparse
import json
from pathlib import Path
import tempfile

from playwright.sync_api import expect, sync_playwright
from check_research_674 import serve
from research_lab_launch import prepare


def exercise(page,root,industrial=False):
    gen,profile,field=("V12","1-17","industrial") if industrial else ("V11","1-16","living")
    expect(page.locator('#city-profile')).to_have_value('real-economy-v1-14')
    page.select_option('#generation-main',gen)
    expect(page.locator('#start-city')).to_be_disabled()
    expect(page.locator('#city-risk')).to_contain_text('1.16')
    page.select_option('#city-profile','real-economy-v'+profile)
    page.fill('#city-npcs','9')
    page.select_option('#generation-main',gen)
    page.select_option('#'+field+'-trial','H')
    if industrial:
        page.locator('#commerce-specialize').evaluate("e=>e.click()")
        page.locator('#commerce-announced-retail').evaluate("e=>e.click()")
        page.locator('#commerce-surplus').evaluate("e=>e.click()")
    page.locator('#city-motion').evaluate('el=>el.open=true')
    page.select_option('#city-speed','1.20')
    page.fill('#city-ticks','240')
    for key,value in [('city-recovery-interval',240),('city-seed-count',1)]:
        page.locator('#'+key).evaluate("(e,v)=>{e.value=v;e.dispatchEvent(new Event('input',{bubbles:true}))}",value)
    page.wait_for_selector('#start-city:enabled',timeout=90000)
    plan=page.evaluate('buildCityPlan()')
    assert set(plan['generations'].values())=={gen} and plan['opening'][field+'Trial']=='H'
    assert 'productionTrial' not in plan['opening'] and plan['movementSpeedMultiplier']==1.2
    assert plan['commerce'].get('specialize',False)==industrial
    assert plan['commerce'].get('announcedRetail',False)==industrial
    assert plan['commerce'].get('limitSurplus',False)==industrial
    path=root/'roundtrip.json'
    path.write_text(json.dumps(plan),encoding='utf-8')
    page.select_option('#city-profile','real-economy-v1-14')
    page.set_input_files('#city-import',path)
    expect(page.locator('#city-import-status')).to_contain_text('Загружен')
    page.wait_for_selector('#start-city:enabled',timeout=90000)
    assert page.evaluate('buildCityPlan()')==plan
    with page.expect_response('**/api/queue',timeout=120000) as queued:
        page.click('#start-city')
    assert queued.value.ok,queued.value.text()[:1400]
    page.wait_for_function("()=>page==='detail'&&currentSeries()?.jobs.every(j=>['succeeded','failed'].includes(j.status))",timeout=180000)
    jobs=page.evaluate('currentSeries().jobs')
    assert len(jobs)==1 and jobs[0]['status']=='succeeded',str(jobs)[:1400]
    target=root/jobs[0]['result']
    scenario=json.loads((target/'scenario.json').read_bytes())
    living=scenario['economy']['industry']['supply']['living']
    assert scenario['population']==200 and living['components'] and living['regionalMinor']==175
    assert scenario['economy']['movement']['movementPercent']==120
    from research_activity import Activity, tables
    activity=Activity(scenario,json.loads((target/'final-state.json').read_bytes()))
    with (target/'events.jsonl').open() as stream:
        for event in stream:
            activity.observe(json.loads(event))
    assert len(tables(activity.result()))==3
    if industrial:
        assert scenario['economy']['workshops']['industrialPace']==4
        assert scenario['economy']['development']['paidFactor']==3
    print(gen,profile,'· H · 240 · 200 · T100 · x1.2',flush=True)


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('--chromium',default='/usr/bin/chromium')
    parser.add_argument('--industrial',action='store_true')
    args=parser.parse_args()
    with tempfile.TemporaryDirectory() as work:
        root=Path(work)
        prepare(root)
        with sync_playwright() as pw:
            browser=pw.chromium.launch(executable_path=args.chromium)
            page=browser.new_page(viewport=dict(width=1400,height=920))
            errors=[]
            page.on('pageerror',lambda e: errors.append(str(e)))
            page.set_default_timeout(30000)
            with serve(root,page):
                exercise(page,root,args.industrial)
            browser.close()
            assert not errors,errors
