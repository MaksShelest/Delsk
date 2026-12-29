"""Сквозная проверка ленты в Chromium на реальном мире V12–V18."""
import argparse
import csv
import io
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import zipfile

from playwright.sync_api import expect, sync_playwright
from check_research_674 import serve
from research_analysis import capture, economic_package
from research_lab_launch import ROOT, prepare


def exercise(root, browser, plan_file, policy="V12"):
    page=browser.new_page(viewport=dict(width=1320,height=900),permissions=['clipboard-write','clipboard-read'])
    page.set_default_timeout(30000)
    errors=[]
    page.on('pageerror',lambda e: errors.append(str(e)))
    with serve(root,page) as (lab,_):
        expect(page.locator('#city-diary')).to_have_value('strategic')
        page.set_input_files('#city-import',plan_file)
        expect(page.locator('#city-import-status')).to_contain_text('Загружен')
        plan=page.evaluate('buildCityPlan()')
        assert plan['ticks']==70000 and plan['generations']=={str(i):policy for i in range(1,12)},str(plan)[:800]
        assert plan['economy']==('real-economy-v1-21' if policy=='V18' else 'real-economy-v1-20' if policy=='V17' else 'real-economy-v1-19' if policy=='V16' else 'real-economy-v1-18' if policy in ('V14','V15','V15.1') else 'real-economy-v1-17')
        if policy in ('V14','V15','V15.1','V16','V17','V18'):
            assert all(plan['cityTrial'].values())
            if policy=='V18':
                expect(page.locator('#generation-summary')).to_contain_text('1.21')
                expect(page.locator('#generation-summary')).to_contain_text('V14')
            if policy=='V14':
                assert plan['cityStrategy']=='H'
            else:
                assert 'cityStrategy' not in plan
            page.uncheck('#city-migration')
            assert not page.evaluate('buildCityPlan().cityTrial.migration')
            page.check('#city-migration')
        page.select_option('#city-diary','extended',force=True)
        assert page.evaluate('buildCityPlan().decisionJournal')=='extended'
        page.select_option('#city-diary','strategic',force=True)
        page.fill('#city-ticks','1200')
        page.locator('#city-recovery-interval').evaluate("el=>{el.value='1000';el.dispatchEvent(new Event('input',{bubbles:true}))}")
        page.click('#start-city')
        page.wait_for_function("()=>page==='detail'&&!!$('attempt').value",timeout=90000)
        page.click('#detail-tabs [data-tab=diary]')
        page.wait_for_function("()=>currentSeries().jobs[0].progress?.tick>270||currentSeries().jobs[0].status!=='running'",timeout=90000)
        page.click('#diary-refresh')
        expect(page.locator('.diary-entry').first).to_be_visible(timeout=60000)
        page.wait_for_function("()=>['succeeded','failed'].includes(currentSeries().jobs[0].status)",timeout=120000)
        assert page.evaluate('currentSeries().jobs[0].status')=='succeeded'
        page.click('#diary-refresh')
        expect(page.locator('#diary-model')).to_contain_text('Без взаимных коллизий')
        expect(page.locator('#diary-more')).to_be_enabled()
        page.click('#diary-more')
        expect(page.locator('#diary-back')).to_be_enabled()
        if policy in ('V14','V15','V15.1','V16','V17','V18'):
            page.select_option('#diary-filters [name=actor]','0')
            page.click('#diary-filters [type=submit]')
            expect(page.locator('.diary-entry').first).to_contain_text('Город')
            page.click('#diary-filters [type=reset]')
        if policy in ('V13','V14','V15','V15.1','V16','V17','V18'):
            page.select_option('#diary-filters [name=category]','business')
            page.fill('#diary-filters [name=search]','Location')
            page.click('#diary-filters [type=submit]')
            expect(page.locator('.diary-entry').first).to_contain_text('Выбор участка')
            page.click('#diary-filters [type=reset]')
        page.select_option('#diary-filters [name=actor]','4')
        page.fill('#diary-filters [name=from]','250')
        page.fill('#diary-filters [name=to]','500')
        page.select_option('#diary-filters [name=category]','market')
        page.check('#diary-filters [name=refused]')
        page.fill('#diary-filters [name=search]','NoDemand')
        page.click('#diary-filters [type=submit]')
        expect(page.locator('.diary-entry').first).to_contain_text('подтверждённого спроса')
        expect(page.locator('#diary-status')).not_to_contain_text('Читаем')
        assert all('№4' in x for x in page.locator('.diary-entry header').all_text_contents())
        page.locator('.diary-entry summary').first.click()
        page.locator('[data-copy]').first.click()
        expect(page.locator('[data-copy]').first).to_have_text('Скопировано')
        page.click('#diary-filters [type=reset]')
        page.locator('#diary-feed [data-previous]').first.click()
        expect(page.locator('#diary-status')).to_contain_text('Связанные записи')
        expect(page.locator('#diary-feed article')).to_have_count(1)
        page.click('#diary-back')
        expect(page.locator('#diary-feed article')).to_have_count(40)
        current=page.evaluate('attemptParams()')
        s=capture(lab,current['id'],current['job'],current['attempt'])
        with (root/'check.zip').open('wb') as out:
            economic_package(s,out)
        with zipfile.ZipFile(root/'check.zip') as archive:
            assert not archive.testzip()
            assert {'decision-summary.csv','decision-journal.md','inactivity-episodes.csv','movement-recovery.csv',
                    'performance-phases.csv','investment-observation.csv'}<=set(archive.namelist())
            if policy in ('V14','V15','V15.1','V16','V17','V18'):
                for name in ('population-history','migration','migration-blockers','shop-levels','shop-upgrades',
                             'shelf-history','shelf-rotation','shelf-utilization','unsold-stock','retail-opportunities',
                             'handcart-usage','owner-mobility','vehicle-usage','duplicate-capacity',
                             'investment-followup','owner-business-summary'):
                    data=archive.read(name+'.csv').splitlines()
                    if name in ('migration','shop-levels','shelf-history','owner-mobility','handcart-usage'):
                        assert len(data)>1,name
            if policy in ('V13','V14','V15','V15.1','V16','V17','V18'):
                for name in ('business-plans','location-decisions','location-alternatives','investment-comparison',
                             'owner-time-budget','business-capacity','bottlenecks','extraction-machines','route-stops',
                             'combined-routes','supply-alternatives','b2b-by-item','b2b-by-pair','import-substitution',
                             'automation-efficiency'):
                    content=archive.read(name+'.csv')
                    if name in ('location-decisions','location-alternatives','owner-time-budget','business-capacity'):
                        assert len(content.splitlines())>1,name
            if policy in ('V17','V18'):
                assert 'entry-transport.csv' in archive.namelist()
                assert len(archive.read('efficiency-forecast.csv').splitlines())>1
            if policy in ('V15','V15.1','V16'):
                assert len(archive.read('owner-value.csv').splitlines())>1
                assert 'decision-alternatives.csv' in archive.namelist()
            rows=list(map(json.loads,archive.read('decision-journal.jsonl').splitlines()))
            summary=list(csv.DictReader(io.StringIO(archive.read('decision-summary.csv').decode('utf-8-sig'))))
            investments=list(csv.DictReader(io.StringIO(archive.read('investment-observation.csv').decode('utf-8-sig'))))
            assert any(r['commissionedTick'] and r['decisionTick'] and int(r['commissionedTick'])>int(r['paidTick']) for r in investments)
            measured=[r for r in investments if r['utilization']]
            assert measured and all(int(r['utilizationFromTick'])>int(r['commissionedTick']) and
                                    int(r['utilizationThroughTick'])<=1200 and
                                    float(r['utilization'])==int(r['advancedTicks'])/int(r['lineTicks']) for r in measured)
            assert sum(int(x['records']) for x in summary)==sum(r['actor']!=0 for r in rows)
            assert any(r['repeats']>1 and r['data']['status']=='declined' for r in rows)
            assert any(r['data']['status']=='failed' for r in rows)
            cfg=json.loads(archive.read('settings.json'))
            assert cfg['entrepreneurFlags']['1']['announcedRetail'] is False
            assert cfg['decisionJournal']=='strategic' and cfg['migration'] is (policy in ('V14','V15','V15.1','V16','V17','V18'))
        # Независимая загрузка конечной точки обычной партии, с теми же настройками
        # дневника. После --load исходный профиль и список агентов не передаются.
        completed=root/current['id']/'runs'/current['job']/str(current['attempt'])
        recovery=completed.with_name(completed.name+'-world.save.json')
        assert recovery.with_name(recovery.name+'.decisions-t1000.zip').is_file()
        with tempfile.TemporaryDirectory() as restored:
            output=Path(restored)/'resumed'
            subprocess.run([sys.executable,'docs/research/e6-10/bench.py',output,
                            '--load',recovery.resolve(),'--ticks','1200','--interval','0',
                            '--decision-journal','strategic'],cwd=ROOT,check=True)
            after=output/'run'
            for name in ('decision-journal.jsonl','ledger.jsonl','commands.jsonl','events.jsonl','economy-diagnostics.json'):
                assert (after/name).read_bytes()==(completed/name).read_bytes(),name
            for name,fields in [
                ('summary.json',('stateHash','controllerStateHash','tick')),
                ('resolved-settings.json',('movementModel','movementSpeedMultiplier','entrepreneurFlags',
                    'economyProfileId','decisionJournal','migration','seed'))]:
                a,b=(json.loads((folder/name).read_bytes()) for folder in (completed,after))
                assert all(a[k]==b[k] for k in fields),name
            assert b['effectiveEconomy']==json.loads((after/'scenario.json').read_bytes())['economy']
            assert all(y['actorId']==x['actorId'] and y['state']=={'settings':x['state']['settings']}
                       for x,y in zip(a['controllers'],b['controllers'],strict=True))
        assert not errors,errors
        print(len(rows),'записей, лента и ZIP проверены',flush=True)


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('--chromium',default='/usr/bin/chromium')
    parser.add_argument('--output',type=Path)
    parser.add_argument('--v13',action='store_true')
    parser.add_argument('--v14',action='store_true')
    parser.add_argument('--v18',action='store_true')
    parser.add_argument('--v17',action='store_true')
    parser.add_argument('--v16',action='store_true')
    parser.add_argument('--v151',action='store_true')
    parser.add_argument('--v15',action='store_true')
    args=parser.parse_args()
    with tempfile.TemporaryDirectory() as work, sync_playwright() as pw:
        folder=args.output or Path(work)
        prepare(folder)
        browser=pw.chromium.launch(executable_path=args.chromium)
        if args.v18:
            exercise(folder,browser,ROOT/'docs/research/e6-16/lab.json','V18')
        elif args.v17:
            exercise(folder,browser,ROOT/'docs/research/e6-15/lab.json','V17')
        elif args.v16:
            exercise(folder,browser,ROOT/'docs/research/e6-14/lab.json','V16')
        elif args.v151:
            exercise(folder,browser,ROOT/'docs/research/e6-13-1/lab.json','V15.1')
        elif args.v15:
            exercise(folder,browser,ROOT/'docs/research/e6-13/lab.json','V15')
        elif args.v14:
            exercise(folder,browser,ROOT/'docs/research/e6-12/lab.json','V14')
        elif args.v13:
            exercise(folder,browser,ROOT/'docs/research/e6-11/lab.json','V13')
        else:
            exercise(folder,browser,ROOT/'docs/research/e6-10/lab.json')
        browser.close()
