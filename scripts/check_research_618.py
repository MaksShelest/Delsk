"""E6.18. Совместимость профилей, поколений и протокола лаборатории."""
import argparse
from copy import deepcopy
from pathlib import Path
import tempfile

from research_catalog import CURRENT, HYBRIDS, POLICIES
from research_lab import CURRENT_ECONOMY, LAB_PROFILE, ORDINARY_PROFILES, PROFILE_CATALOG, ROOT, expand, read


def plans(folder):
    for file in sorted((ROOT/'docs/research/e6-18/plans').glob('*.json')):
        spec=read(file)
        _, _, (arm,)=expand(spec,folder)
        assert arm['economy']['id']==spec['economy'],file.name
    assert CURRENT_ECONOMY == 'real-economy-v1-8' and LAB_PROFILE['id'] == 'real-economy-v1-14' and CURRENT == 'V9'
    assert {'V18','V19','V20'} <= set(HYBRIDS)
    stock = next(p for p in POLICIES if p['id']=='V19')
    assert stock['control']=='V18' and stock['technical']=='entrepreneur-v19-stock'
    profile = next(p for p in PROFILE_CATALOG if p['id']=='real-economy-v1-22')
    assert 'choice' not in profile and ORDINARY_PROFILES[profile['key']]=='real-v1-22'

    def reject(plan, message):
        try:
            expand(plan, folder)
        except ValueError as error:
            assert message in str(error), error
            return
        raise AssertionError('Принят несовместимый план')

    control = read(ROOT/'docs/research/e6-16/lab.json')
    from research_catalog import STRATEGY_ECONOMIES
    for key in STRATEGY_ECONOMIES:
        for generation in ('V18','V19','V20'):
            roster = dict.fromkeys(control['generations'], generation)
            plan = control | dict(economy=key, generations=roster)
            _, _, (arm,) = expand(plan, folder)
            assert arm['controllers']['generations']==roster and arm['ordinary']['cityTrial']==plan['cityTrial']
            assert arm['economy']['id']==key
            supply=arm['economy']['world']['rules']['enterpriseSupply']['continuous']
            assert supply.get('reuseOutput',False)==key.endswith('-22')
            if key.endswith(('-income70','-city')):
                assert arm['economy']['world']['rules']['cityDemand']['wagePercent']==70
            reject(plan | dict(economy='real-economy-v1-20'), '1.21, 1.22 или 1.23')
        pair = {k:v for k,v in plan.items() if k not in ('generations','marketStyles')}
        pair['factors'] = [dict(path='npc.generation',values=['V18','V19'])]
        _, _, arms = expand(pair, folder)
        assert [set(a['controllers']['generations'].values()) for a in arms]==[{'V18'},{'V19'}]

    cfg = dict(profile='Проверка',role='strategy',timeoutMilliseconds=5000,contextBytes=8192,parallelism=1,
               api=dict(endpoint='http://127.0.0.1:8000/v1/',model='local'))
    model = dict(strategy=dict(version='v18-choice-1',timing='strict',onError='continue',
                               intervalTicks=500,ttlTicks=300,actors={'1':cfg,'4':dict(cfg,role='consultant')}))
    mixed = plan | dict(mode='hybrid',strategyPair=True,modelData=model,modelProvider='openai',
                        generations=roster | {'4':'V18'},commerce=dict(plan['commerce'],pickupPolicy='bid-v1'))
    _, resulting, (base,variant) = expand(mixed, folder)
    assert resulting==model and base['mode']=='algorithmic' and base['controllers']==variant['controllers']
    assert variant['controllers']['commerce']['pickupPolicy']=='bid-v1'
    reject(mixed | dict(generations=roster | {'1':'V1'}), 'совместимую роль')
    reject(mixed | dict(generations=roster | {'2':'V14'}), 'самовывозе')
    wrong = deepcopy(mixed)
    wrong['modelData']['strategy']['version'] = 'v19-choice-1'
    reject(wrong, 'v18-choice-1')
    print('Профили, поколения, прямое и парное сравнение, смешанный состав и ограничения проверены')


def form(folder, chromium):
    from check_research_674 import serve
    from playwright.sync_api import expect, sync_playwright
    with sync_playwright() as pw:
        browser = pw.chromium.launch(executable_path=chromium)
        page = browser.new_page(viewport=dict(width=1480,height=1080))
        errors=[]
        page.on('pageerror',lambda error:errors.append(str(error)))
        with serve(folder,page):
            page.evaluate("document.getElementById('group-model').open=true")
            page.select_option('#city-management','strategy')
            page.fill('#v18-url','http://127.0.0.1:8000/v1/')
            page.fill('#v18-model','local')
            page.select_option('#v18-preset','pair')
            page.click('#v18-apply')
            page.evaluate('window.designLab.ready')
            original=page.evaluate('buildCityPlan()')
            assert original['economy']=='real-economy-v1-21' and original['strategyPair']
            assert original['generations']=={str(i):'V18' for i in range(1,12)}
            page.locator('#all-stock').evaluate('button=>button.click()')
            changed=page.evaluate('buildCityPlan()')
            assert set(changed['generations'].values())=={'V19'} and changed['modelData']==original['modelData']
            changed['economy']='real-economy-v1-22'
            assert page.evaluate('p=>setCityForm(p)',changed)
            page.evaluate('window.designLab.open()')
            expect(page.locator('#start-city')).to_be_enabled()
            expect(page.locator('#lab-selected')).to_contain_text('1.22')
            page.select_option('#v18-timing','async')
            page.locator('#v18-bid').evaluate('el=>el.click()')
            restored=page.evaluate('buildCityPlan()')
            assert restored['generations']==changed['generations'] and restored['economy']==changed['economy']
            assert restored['modelData']['strategy']['actors']['4']['role']=='consultant'
            assert restored['commerce']['pickupPolicy']=='bid-v1'
            expand(restored, folder)
            page.locator('#all-capacity').evaluate('button=>button.click()')
            pending=page.evaluate('buildCityPlan()')
            assert set(pending['generations'].values())=={'V20'}
            pending['economy']='real-economy-v1-23'
            assert page.evaluate('p=>setCityForm(p)',pending)
            page.evaluate('window.designLab.open()')
            page.evaluate('window.designLab.ready')
            assert not page.locator('#city-risk').text_content(),page.locator('#city-risk').text_content()
            expect(page.locator('#start-city')).to_be_enabled()
            updated=page.evaluate('buildCityPlan()')
            assert updated['economy']==pending['economy'] and updated['modelData']==pending['modelData']
            expand(updated,folder)
            page.select_option('#city-management','algorithmic')
            page.evaluate("""() => {
                document.getElementById('generation-arms').value='stock';
                document.getElementById('generation-pair').click();
            }""")
            pair=page.evaluate('buildCityPlan()')
            assert pair['factors']==[dict(path='npc.generation',values=['V18','V19'])]
            expand(pair,folder)
            for name in ('recommended','trade42','city90','cityLong42'):
                file=ROOT/'docs/research/e6-18/plans'/(name+'.json')
                source=read(file)
                page.evaluate("document.getElementById('city-import-status').textContent=''")
                page.set_input_files('#city-import',file)
                expect(page.locator('#city-import-status')).to_contain_text('Загружен',timeout=20000)
                page.evaluate('window.designLab.ready')
                expect(page.locator('#start-city')).to_be_enabled()
                imported=page.evaluate('buildCityPlan()')
                for key in ('ticks','seeds','ordinaryNpcCount','economy','researchMode','generations',
                            'movementSpeedMultiplier','checkpointInterval','electionPolicy','cityTrial','mode'):
                    assert imported[key]==source[key],(name,key,source[key],imported[key])
                expand(imported,folder)
                print('Импортирован',file.name)
            assert not errors,errors
            print('Форма Chromium, пресет V18, переключение на V19 и V20, импорт и две пары проверены')
        browser.close()


if __name__=='__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--chromium', help='Путь к Chromium для дополнительной проверки формы')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as work:
        folder = Path(work)
        from research_lab_launch import prepare
        prepare(folder)
        plans(folder)
        if args.chromium:
            form(folder,args.chromium)
