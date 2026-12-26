"""Дополнительная проверка конструктора лаборатории с исходным контроллером."""
import json
from pathlib import Path
import sys
import tempfile
import zipfile
from playwright.sync_api import sync_playwright,expect
sys.path.insert(0,str(Path(__file__).resolve().parents[3]/'scripts'))
from check_research_674 import serve
from research_lab_launch import prepare

def control(page,root):
    expect(page.locator('#city-profile')).to_have_value('real-economy-v1-14')
    page.select_option('#city-profile','real-economy-v1-15-supply')
    page.select_option('#generation-main','V9')
    page.select_option('#city-map','scenarios/vnext/compact-valley-i6c8c.json')
    page.fill('#city-npcs','5')
    page.fill('#city-ticks','240')
    page.fill('#city-seed','137')
    page.click('#quick-add')
    page.fill('#quick-search','Население на участника')
    page.locator('#quick-list button').filter(has_text='Население на участника').first.click()
    if not page.locator('[data-quick]').filter(has_text='Население на участника').count():
        page.locator('#quick-list button').first.click()
    population=page.locator('[data-quick]').filter(has_text='Население на участника').locator('input,select')
    if population.evaluate('e=>e.tagName')=='SELECT':population.select_option('18')
    else:population.fill('18')
    for key,value in [('city-recovery-interval',240),('city-seed-count',1)]:
        page.locator('#'+key).evaluate("(e,v)=>{e.value=v;e.dispatchEvent(new Event('input',{bubbles:true}))}",value)
    p=page.evaluate('buildCityPlan()')
    print(p['scenario'],p['seeds'],p['design']['economy'],p['generations'],p['opening'])
    assert not p['opening'].get('preparedSupply') and set(p['generations'].values())=={'V9'}
    assert p['seeds']==[137] and p['ordinaryNpcCount']==5 and p['ticks']==240
    with page.expect_response('**/api/queue',timeout=120000) as queued:
        page.click('#start-city')
    assert queued.value.ok,queued.value.text()[:400]
    page.wait_for_function("()=>page==='detail'&&currentSeries()?.jobs.every(j=>['succeeded','failed'].includes(j.status))",timeout=120000)
    jobs=page.evaluate('currentSeries().jobs')
    assert len(jobs)==1 and jobs[0]['status']=='succeeded',str(jobs)[:420]
    target=root/jobs[0]['result']
    manifest=json.loads((target/'manifest.json').read_bytes())
    city=json.loads((target/'economy-diagnostics.json').read_bytes())['community'][-1]
    print(manifest['scenarioId'],manifest['participantCount'],city['tick'],city['city']['residents'])
    assert manifest['participantCount']==6 and manifest['seed']==137 and 'compact' in manifest['scenarioId']
    assert city['tick']==240 and city['city']['residents']==108
    if not page.locator('#analysis').evaluate('el=>el.open'):
        page.click('#analysis summary')
    with page.expect_download(timeout=60000) as archive:
        page.click('#economy-analysis')
    with zipfile.ZipFile(archive.value.path()) as z:
        assert not z.testzip()
        model=json.loads(z.read('city-economy.json'))
        assert model['settings']['profile']==p['economy'] and model['income']['paidTicks']>0
        assert all(g['error']==0 for g in model['experiment']['goods'])

def main():
    with tempfile.TemporaryDirectory() as work, sync_playwright() as pw:
        root=Path(sys.argv[1]) if len(sys.argv)>1 else Path(work)
        prepare(root)
        browser=pw.chromium.launch(executable_path='/usr/bin/chromium')
        page=browser.new_page(viewport=dict(width=1400,height=920))
        errors=[]
        page.on('pageerror',lambda e: errors.append(str(e)))
        with serve(root,page):control(page,root)
        browser.close()
        assert not errors,errors

if __name__=='__main__':main()
