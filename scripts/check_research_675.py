"""Приёмка E6.7.5 в Chromium. Длинные планы открываются только в форме."""
import argparse
import csv
import io
import json
from pathlib import Path
import tempfile
import zipfile

from playwright.sync_api import expect, sync_playwright
from check_research_674 import serve
from research_lab import expand
from research_lab_launch import ROOT, prepare

PLANS=ROOT/'docs/research/e6-7-5/plans'


def import_plan(page,root,path):
    original=json.loads(path.read_bytes())
    expand(original,root)
    page.evaluate("document.getElementById('city-import-status').textContent=''")
    page.set_input_files('#city-import',path)
    expect(page.locator('#city-import-status')).to_contain_text('Загружен')
    plan=page.evaluate('buildCityPlan()')
    mode=original.get('researchMode','scientific')
    assert plan==dict(original,researchMode=mode,id=plan['id'])
    expect(page.locator('[name=city-research-mode]:checked')).to_have_value(mode)
    expect(page.locator('#launch-actual')).to_contain_text('Быстрый' if mode=='fast' else 'Научный')
    expect(page.locator('#launch-actual')).to_contain_text(f"×{plan['movementSpeedMultiplier']:.2f}")


def short_series(page,root,worlds,mode):
    page.locator('#city-ticks').fill('240')
    page.locator('#city-recovery-interval').evaluate("el=>{el.value='240';el.dispatchEvent(new Event('input',{bubbles:true}))}")
    page.locator('#city-seed-count').evaluate("(el,n)=>{el.value=n;el.dispatchEvent(new Event('input',{bubbles:true}))}",worlds)
    plan=page.evaluate('buildCityPlan()')
    assert plan['ticks']==240 and len(plan['seeds'])==worlds and plan['researchMode']==mode
    page.click('#start-city')
    page.wait_for_function("()=>page==='detail'&&currentSeries()?.jobs.every(j=>['succeeded','failed'].includes(j.status))",timeout=120000)
    jobs=page.evaluate('currentSeries().jobs')
    assert len(jobs)==worlds and all(j['status']=='succeeded' for j in jobs),str(jobs)[:1200]
    for j in jobs:
        path=root/j['result']
        for name in ('manifest','resolved-settings','run-progress','summary','economy-diagnostics'):
            data=json.loads((path/(name+'.json')).read_bytes())
            assert data['researchMode']==mode and data['perTickHashes']==(mode=='scientific')
        with (path/'metrics.csv').open() as f:
            rows=list(csv.DictReader(f))
        assert len(rows)==240 and sum(bool(r['state_hash']) for r in rows)==(240 if mode=='scientific' else 1)
    expect(page.locator('#series-bytes')).to_contain_text('Быстрый' if mode=='fast' else 'Научный')
    if not page.locator('#analysis').evaluate('el=>el.open'):
        page.click('#analysis summary')
    with page.expect_download(timeout=60000) as archive:
        page.click('#economy-analysis')
    with zipfile.ZipFile(archive.value.path()) as z:
        assert not z.testzip()
        for name in ('manifest','analysis','performance-diagnostics','diagnostics'):
            assert json.loads(z.read(name+'.json'))['researchMode']==mode
        assert mode.upper() in z.read('report.md').decode()
        assert json.loads(z.read('settings.json'))['simulation']['researchMode']==mode
        model=json.loads(z.read('city-economy.json'))
        assert model['flows']['error']==0 and model['flows']['consumerImports']==model['income']['imports']>0
        assert len(model['signals'])==15 and len(model['businesses'])==10
        rows=list(csv.DictReader(io.StringIO(z.read('consumer-market.csv').decode('utf-8-sig'))))
        assert len(rows)==15 and sum(int(r['paidMinor']) for r in rows)==model['income']['spent']
        assert {'entrepreneurs.csv','consumer-signals.csv','city-balance.csv'}<=set(z.namelist())
        assert not json.loads(z.read('manifest.json'))['incomplete'],z.read('diagnostics.json')[:800]
        if plan['economy']=='real-economy-v1-14':
            assert {'consumer-orders.csv','production-chains.csv','market-decisions.csv'}<=set(z.namelist())
            assert len(z.namelist())==len(set(z.namelist()))
            assert model['settings']['policy']['businessTax']==1
            assert model['audit']['orders'] and len(model['audit']['chains'])>=102
    print('Проверены',mode,worlds,'× 240',flush=True)


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument('--chromium',default='/usr/bin/chromium')
    parser.add_argument('--live',action='store_true')
    args=parser.parse_args()
    with tempfile.TemporaryDirectory() as work, sync_playwright() as pw:
        root=Path(work)
        prepare(root)
        browser=pw.chromium.launch(executable_path=args.chromium)
        page=browser.new_page(viewport=dict(width=1400,height=920))
        errors=[]
        page.on('pageerror',lambda e: errors.append(str(e)))
        page.set_default_timeout(12000)
        with serve(root,page):
            assert page.evaluate('buildCityPlan().researchMode')=='fast'
            expect(page.locator('#city-profile')).to_have_value('real-economy-v1-14')
            page.check('[name=city-research-mode][value=scientific]')
            expect(page.locator('#launch-actual')).to_contain_text('Научный')
            assert page.locator('#generation-main option').filter(has_text='актуальная').count()==1
            assert page.locator('#city-profile option').filter(has_text='актуальная').count()==1
            for name in 'ABCDEF':
                import_plan(page,root,ROOT/'docs/research/e6-7-6/plans'/(name+'.json'))
            expect(page.locator('#launch-actual')).to_contain_text('B2B 1%')
            expect(page.locator('#launch-actual')).to_contain_text('20 / 25 / 50 / 75 / 100')
            for query,key,value in [('Налог B2B','balance:rules.industry.city.businessTax',5),
                                    ('Основное питание','balance:rules.industry.city.consumer.windows.staples',10),
                                    ('Горизонт V9','id:forecast-horizon',6)]:
                page.click('#quick-add')
                page.fill('#quick-search',query)
                page.locator('#quick-list button').filter(has_text=query).first.click()
                page.locator(f'[data-quick="{key}"] input').fill(str(value))
            assert page.locator('[data-quick]').count()==3
            changed=page.evaluate('buildCityPlan()')
            assert changed['design']['economy']['rules.industry.city.businessTax']==5
            assert changed['design']['economy']['rules.industry.city.consumer.windows.staples']==10
            assert changed['movementSpeedMultiplier']==1
            expect(page.locator('#launch-actual')).to_contain_text('B2B 5%')
            expect(page.locator('#launch-actual')).to_contain_text('10 / 25 / 50 / 75 / 100')
            assert page.evaluate('buildCityPlan().commerce.forecast.horizonPeriods')==6
            expect(page.locator('#launch-actual')).to_contain_text('прогноз V9 6')
            print('Проверены A–F E6.7.6 без запуска',flush=True)
            import_plan(page,root,ROOT/'docs/research/e6-7-4/plans/C.json')
            for name in 'ACDB':
                import_plan(page,root,PLANS/(name+'.json'))
            print('Импорт C 1.12 и A–D 1.13/1.12 прошёл без запуска',flush=True)
            if args.live:
                short_series(page,root,2,'fast')
                page.click('#detail-actions summary')
                page.click('#duplicate')
                page.wait_for_selector('#start-city:visible')
                assert page.evaluate('buildCityPlan().researchMode')=='fast'
                page.check('[name=city-research-mode][value=scientific]')
                short_series(page,root,1,'scientific')
                page.click('nav [data-page=new]')
                page.click('[data-city-form]')
                import_plan(page,root,ROOT/'docs/research/e6-7-6/plans/D.json')
                short_series(page,root,1,'fast')
        if args.live:
            with serve(root,page) as (lab,_):
                assert sorted(s['plan']['researchMode'] for s in lab.series)==['fast','fast','scientific']
                assert all(j['researchMode']==s['plan']['researchMode'] for s in lab.series for j in s['jobs'])
        browser.close()
        assert not errors,errors


if __name__=='__main__':
    main()
