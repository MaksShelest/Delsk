"""E6.7.9. Проверка конструктора, импорта плана и итогового архива."""
import argparse
import json
from pathlib import Path
import tempfile
import zipfile

from playwright.sync_api import expect, sync_playwright
from check_research_674 import serve
from research_lab_launch import prepare


def exercise(page, root, trade=False, supply=False, integrated=False, production=False):
    expect(page.locator('#city-profile')).to_have_value('real-economy-v1-14')
    page.select_option('#city-profile','real-economy-v1-15-supply' if supply else 'real-economy-v1-15-trade' if trade else 'real-economy-v1-15')
    expect(page.locator('#launch-actual')).to_contain_text('подряд')
    if trade:
        # В маленьком городе общий лимит может быть меньше неделимого комплекта.
        page.fill('#city-npcs','9')
    if integrated:
        page.select_option('#generation-main','V10' if production else 'V9E')
        if production:
            page.select_option('#production-trial','T170-balanced')
            page.locator('#city-motion').evaluate('el=>el.open=true')
            page.select_option('#city-speed','1.20')
        page.check('#prepared-supply')
    prefix='rules.industry.city.policy.'
    for title,key in [('Доступность подряда','contracts'),('Изменение населения','migration'),
                      ('Переходы с удалённой работы','dynamicEmployment')]:
        page.click('#quick-add')
        page.fill('#quick-search',title)
        page.locator('#quick-list button').filter(has_text=title).first.click()
        row=page.locator(f'[data-quick="balance:{prefix+key}"]')
        if key=='contracts':
            row.locator('select').select_option('Recovery')
        else:
            row.locator('input').check()
    if trade:
        page.click('#quick-add')
        page.fill('#quick-search','Компенсация учреждениям')
        page.locator('#quick-list button').filter(has_text='Компенсация учреждениям').first.click()
        page.locator('#quick-list button').filter(has_text='Доступность подряда').first.click()
        page.locator(f'[data-quick="balance:{prefix}institutions.socialShare"] input').fill('60')
    page.locator('#city-ticks').fill('240')
    for key,value in [('city-recovery-interval',240),('city-seed-count',1)]:
        page.locator('#'+key).evaluate("(e,v)=>{e.value=v;e.dispatchEvent(new Event('input',{bubbles:true}))}",value)
    plan=page.evaluate('buildCityPlan()')
    if integrated:
        assert plan['opening']['preparedSupply'] and set(plan['generations'].values())=={'V10' if production else 'V9E'}
        if production:
            assert plan['opening']['productionTrial']=='T170-balanced' and plan['movementSpeedMultiplier']==1.2
    changes=plan['design']['economy']
    assert changes[prefix+'contracts']=='Recovery' and changes[prefix+'migration'] and changes[prefix+'dynamicEmployment']
    path=root/'roundtrip.json'
    path.write_text(json.dumps(plan),encoding='utf-8')
    page.select_option('#city-profile','real-economy-v1-14')
    page.set_input_files('#city-import',path)
    expect(page.locator('#city-import-status')).to_contain_text('Загружен')
    assert page.evaluate('buildCityPlan()')==plan
    with page.expect_response('**/api/queue',timeout=120000) as queued:
        page.click('#start-city')
    assert queued.value.ok,queued.value.text()[:1400]
    page.wait_for_function("()=>page==='detail'&&currentSeries()?.jobs.every(j=>['succeeded','failed'].includes(j.status))",timeout=120000)
    jobs=page.evaluate('currentSeries().jobs')
    assert len(jobs)==1 and jobs[0]['status']=='succeeded',str(jobs)[:1400]
    target=root/jobs[0]['result']
    profile=json.loads((target/'economy-profile.json').read_bytes())
    policy=profile['world']['rules']['industry']['city']['policy']
    assert profile['id']==plan['economy'] and policy['migration'] and policy['contracts']=='Recovery'
    assert profile['vNext']['projectionPayloadSha256']
    if production:
        resolved=json.loads((target/'scenario.json').read_bytes())['economy']
        assert resolved['workshops']['trial']==dict(durationPercent=170,wageBasisPoints=7000)
        assert resolved['movement']['movementPercent']==120
    if not page.locator('#analysis').evaluate('el=>el.open'):
        page.click('#analysis summary')
    with page.expect_download(timeout=60000) as archive:
        page.click('#economy-analysis')
    with zipfile.ZipFile(archive.value.path()) as z:
        assert not z.testzip()
        assert 'Денежный поток собственников' in z.read('report.md').decode()
        model=json.loads(z.read('city-economy.json'))
        assert model['settings']['profile']==plan['economy'] and model['income']['paidTicks']>0
        assert model['settings']['profileVersion']=='1.15'
        if production:
            assert model['settings']['productionTrial']=='T170-balanced'
        if supply:
            assert profile['world']['rules']['industry']['supply']['serviceTicks']==500
            assert 'WholesaleSale' in {row['kind'] for row in model['experiment']['commerce']['supply']}
            assert any(name.endswith('city-supply.csv') for name in z.namelist())
        if trade:
            assert policy['institutions']['socialShare']==60
            assert 'Оплаченный товарооборот' in z.read('report.md').decode()
            assert model['experiment']['commerce']['kits'][0]['reason']=='NoParticipants'
            for key in ('turnover','institutions','kits','orders','windows'):
                assert any(name.endswith('city-'+key+'.csv') for name in z.namelist()),key
        assert model['settings']['projectionPayloadSha256']==profile['vNext']['projectionPayloadSha256']
        assert model['settings']['projectionPayloadSha256'] in z.read('report.md').decode()
        assert all(g['error']==0 for g in model['experiment']['goods'])
        assert all(any(name.endswith('city-'+key+'.csv') for name in z.namelist()) for key in ('owners','goods','durables'))
    print('План, повторный импорт, запуск и архив 1.15 проверены',flush=True)


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('--chromium',default='/usr/bin/chromium')
    parser.add_argument('--trade',action='store_true')
    parser.add_argument('--supply',action='store_true')
    parser.add_argument('--integrated',action='store_true')
    parser.add_argument('--production',action='store_true')
    args=parser.parse_args()
    args.integrated |= args.production
    args.supply |= args.integrated
    with tempfile.TemporaryDirectory() as work, sync_playwright() as pw:
        root=Path(work)
        prepare(root)
        browser=pw.chromium.launch(executable_path=args.chromium)
        page=browser.new_page(viewport=dict(width=1400,height=920))
        errors=[]
        page.on('pageerror',lambda e: errors.append(str(e)))
        page.set_default_timeout(16000)
        with serve(root,page):
            exercise(page,root,args.trade or args.supply,args.supply,args.integrated,args.production)
        browser.close()
        assert not errors,errors
