"""Приёмка формы E6.17 с реальным сервером лаборатории и локальным имитатором."""
import argparse
from pathlib import Path
import tempfile

from playwright.sync_api import expect, sync_playwright
from check_research_674 import serve
from research_lab_launch import prepare
from check_v18_strategy import simulator


def exercise(page,folder):
    errors=[]
    page.on('pageerror',lambda error:errors.append(str(error)))
    with simulator() as api, serve(folder,page):
        page.evaluate("document.getElementById('group-model').open=true")
        page.select_option('#city-management','strategy')
        page.fill('#v18-url',f'http://127.0.0.1:{api.server_port}/v1/')
        page.click('#v18-fetch')
        expect(page.locator('#v18-list option')).to_have_count(2)
        page.fill('#v18-model','sim-a')
        page.click('#v18-test')
        expect(page.locator('#v18-connection')).to_contain_text('Намерение проверено',timeout=30000)
        page.click('#v18-save')
        expect(page.locator('#v18-saved option')).to_have_count(2)
        page.click('#v18-auto')
        expect(page.locator('#v18-connection')).to_contain_text('Выбран профиль')
        page.fill('#v18-model','sim-b')
        for mode,expected in [('pure',0),('one',1),('two',2),('different',2),('custom',4),('pair',1)]:
            page.select_option('#city-management','strategy')
            page.select_option('#v18-preset',mode)
            page.click('#v18-apply')
            page.evaluate('window.designLab.ready')
            plan=page.evaluate('buildCityPlan()')
            assert plan['economy']=='real-economy-v1-21' and plan['seeds']==[42]
            assert plan['generations']=={str(i):'V18' for i in range(1,12)} and all(plan['cityTrial'].values())
            assert plan['mode']==('hybrid' if expected else 'algorithmic')
            assert plan.get('strategyPair',False)==(mode=='pair')
            models=plan.get('modelData',{}).get('strategy',{}).get('actors',{})
            assert len(models)==expected and 'pickupPolicy' not in plan['commerce']
            if mode=='different':
                assert {m['api']['model'] for m in models.values()}=={'sim-a','sim-b'}
            expect(page.locator('#support-all')).to_be_disabled()
            expect(page.locator('#lab-selected')).to_contain_text('1.21')
            expect(page.locator('#start-city')).to_be_enabled()
            print(mode,plan['mode'],len(models))
        page.select_option('#v18-timing','async')
        assert page.evaluate('buildCityPlan().modelData.strategy.actors[4].role')=='consultant'
        page.locator('#v18-bid').evaluate('el=>el.click()')
        assert page.evaluate('buildCityPlan().commerce.pickupPolicy')=='bid-v1'
        assert api.calls==[('sim-a',1,0)] and not errors,(api.calls,errors)


if __name__=='__main__':
    args=argparse.ArgumentParser()
    args.add_argument('--chromium',default='/usr/bin/chromium')
    args.add_argument('--output',type=Path)
    options=args.parse_args()
    with tempfile.TemporaryDirectory() as work, sync_playwright() as pw:
        folder=options.output or Path(work)
        prepare(folder)
        browser=pw.chromium.launch(executable_path=options.chromium)
        exercise(browser.new_page(viewport=dict(width=1480,height=1080)),folder)
        browser.close()
