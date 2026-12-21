"""Итоговый экономический ZIP и интерфейс на настоящем журнале без новых тиков."""
from pathlib import Path
import shutil
import sys
import tempfile
import threading
from playwright.sync_api import sync_playwright
from live import DOC, Lab, capture, read, verify
from research_lab_server import make_server

root=Path(sys.argv[1]).resolve()
with tempfile.TemporaryDirectory() as work, sync_playwright() as pw:
    lab=Lab(Path(work),interactive=True)
    for version in ('V5','V6'):
        lab.enqueue(read(DOC/'plans'/(version+'.json')))  # Только --validate-only.
    plan=read(DOC/'plans/V6.json')
    plan.update(ticks=6000,id='e67-c42')
    plan['opening'].pop('frozen')
    key=lab.enqueue(plan)
    job=lab.series[-1]['jobs'][0]
    job.update(attempt=1,status='succeeded')
    folder=lab.views.folder(key)
    shutil.copytree(root/'C42/run',folder/'runs'/job['id']/'1')
    lab.save()
    server=make_server(lab,0)
    threading.Thread(target=server.serve_forever,daemon=True).start()
    try:
        browser=pw.chromium.launch(executable_path=sys.argv[2])
        page=browser.new_page(viewport=dict(width=1340,height=940))
        errors=[]
        page.on('pageerror',lambda error:errors.append(str(error)))
        page.set_default_timeout(12000)
        page.goto(f'http://127.0.0.1:{server.server_port}/')
        page.wait_for_selector('[data-open]',state='attached')
        page.evaluate("([key,id])=>window.openStudy(key,id,'talks')",[key,job['id']])
        assert page.locator('#talk-rows article').count()==12
        page.click('#detail-talks details summary')
        assert page.locator('#talk-links meter').count()>0
        page.click('#detail-talks details summary')
        page.click('#talk-next')
        page.wait_for_selector('#talk-count:has-text("13–24")')
        page.select_option('#talk-status','Fulfilled')
        page.select_option('#talk-item','flour')
        page.fill('#talk-actor','6')
        page.fill('#talk-peer','8')
        page.click('#talk-search')
        page.wait_for_selector('#talk-rows :text("Оплачено 7,25")')
        page.locator('#detail-talks').screenshot(path=root/'commerce.png')
        page.select_option('#talk-view','raw')
        assert any('1570' in text for text in page.locator('#talk-rows pre').all_inner_texts())
        assert not errors,errors
        print('Chromium',browser.version,flush=True)
        browser.close()
    finally:
        server.shutdown()
        server.server_close()
    totals=verify(capture(lab,key,job['id'],'1'),root/'C42.zip')
    assert (totals['requests'],totals['fulfilled'])==(34,7)
