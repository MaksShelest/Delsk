"""Изолированная проверка E4.3 для Linux. Сначала соберите Godot Debug.
Author: Шелестов Максим Евгеньевич.
"""

import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
import zipfile
from pathlib import Path

here = Path(__file__).resolve().parent
original = here.parents[2]
plan = json.loads((here / "plan.json").read_text(encoding="utf-8"))


def until(fn, seconds=40):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        try:
            result = fn()
            if result:
                return result
        except (OSError, ValueError, KeyError, IndexError, StopIteration):
            pass
        time.sleep(0.15)
    raise TimeoutError(str(fn))


def read(p):
    return json.loads(p.read_bytes())


def main(root):
    workspace = root / "artifacts/lab"
    browser = root / "browser.py"
    calls = root / "calls"
    opened = root / "opened"
    browser.write_text(
        "#!"
        + sys.executable
        + """
from pathlib import Path
import os,sys
root=Path(__file__).parent
with (root/'calls').open('a') as f:f.write(sys.argv[-1]+'\\n')
if not (root/'opened').exists():
 from playwright.sync_api import sync_playwright
 with sync_playwright() as pw:
  browser=pw.chromium.launch(executable_path='/usr/bin/chromium',args=['--no-sandbox'])
  page=browser.new_page()
  errors=[]
  page.on('pageerror',lambda e: errors.append(str(e)))
  page.goto(sys.argv[-1],timeout=6000)
  page.locator('#host-version').filter(has_text='Версия').wait_for(timeout=6000)
  page.get_by_text('Перезапустить и обновить лабораторию',exact=True).wait_for(timeout=3000)
  assert not errors,errors
  (root/'opened').write_text(page.title())
  browser.close()
"""
    )
    browser.chmod(0o755)
    for name in ["scripts", "config", "scenarios", "src"]:
        shutil.copytree(
            original / name, root / name, ignore=shutil.ignore_patterns("bin", "obj", ".godot", "__pycache__")
        )
    for name in (
        "ResearchLab.cmd",
        "global.json",
        "Directory.Build.props",
        "Directory.Build.targets",
        "NuGet.Config",
        "nuget.config",
        "Directory.Packages.props",
    ):
        if (original / name).exists():
            shutil.copy(original / name, root / name)
    client = root / "src/Client.Godot"
    shutil.copytree(original / "src/Client.Godot/.godot/mono/temp/bin", client / ".godot/mono/temp/bin")
    os.chdir(root)
    sys.path.insert(0, str(root / "scripts"))
    from research_lab_launch import host_token, local, running_host

    command = [
        sys.executable,
        "scripts/research_lab.py",
        "--prepare",
        "--open-browser",
        "--output",
        str(workspace),
        "--port",
        "0",
    ]
    env = os.environ.copy()
    env.update(
        BROWSER=str(browser),
        XDG_DATA_HOME=str(root / "user"),
        XDG_CONFIG_HOME=str(root / "settings"),
        XDG_CACHE_HOME=str(root / "cache"),
    )
    stream = (root / "host.log").open("ab")
    children = []

    def launch(name, extra=(), detach=False):
        args = command + list(extra) + ["--launch-receipt", str(root / name)]
        if detach:
            godot = os.environ.get("GODOT", "godot")
            subprocess.run(
                [godot, "--headless", "--path", client, "--import"],
                stdout=stream,
                stderr=stream,
                env=env,
                check=True,
                timeout=95,
            )
            subprocess.run(
                [godot, "--headless", "--path", client, "--script", here / "handoff.gd"],
                stdout=stream,
                stderr=stream,
                env=env,
                check=True,
                timeout=30,
            )
            assert not (workspace / "host.json").exists()
            assert "GODOT_LAUNCH_STARTED" in (root / "host.log").read_text(errors="replace")
            name = workspace / "startup" / "last-launch.json"
        else:
            children.append(subprocess.Popen(args, stdout=stream, stderr=stream, env=env))
        receipt = until(lambda: read(root / name), 430 if detach else 185)
        print(name, receipt["version"], receipt["stale"], flush=True)
        assert receipt["browserOpened"], receipt
        return receipt

    def api(host, path, data=None):
        return local(host["url"], "api/" + path, host_token(host["url"]), data)

    def begin(host, paused=False, limit=75):
        key = api(host, "queue", dict(plan, timeoutSeconds=limit))["id"]
        api(host, "start", {})
        path = workspace / key / "runs" / "arm-0-s42-r0"

        def progress():
            return read(path / "1/run-progress.json")

        if limit > 10:
            until(lambda: progress()["tick"] >= 8)
        if paused:
            api(host, "control", dict(id=key, action="paused"))
            until(lambda: progress()["status"] == "paused")
        return key, path

    def verify(key, path, status="cancelled"):
        def latest():
            return next(s for s in read(workspace / "queue.json") if s["id"] == key)["jobs"][0]

        until(lambda: latest()["status"] not in ("running", "queued"))
        j = latest()
        assert j["status"] == status, j.get("error")
        p = read(path / "1/run-progress.json")
        print(status, p["tick"], p["status"], p.get("checkpointTick"), flush=True)
        assert p["status"] == status and p["tick"] > 0
        assert (path / "1-world.save.json").is_file()
        assert read(path / "1/summary.json")["status"] == status
        return j

    try:
        h = launch("initial", detach=True)
        assert opened.exists() and not h["stale"]
        profiles = workspace / "profiles"
        profiles.mkdir(exist_ok=True)
        (profiles / "test.json").write_text("{}")
        with (root / "scripts/research_lab_launch.py").open("a") as f:
            f.write("\n# smoke\n")
        reused = launch("reuse")
        assert reused["instance"] == h["instance"] and reused["stale"]
        h2 = launch("idle", ["--restart"])
        assert h2["instance"] != h["instance"] and h["version"] != h2["version"] and not h2["stale"]
        key, path = begin(h2)
        h3 = launch("running", ["--restart"])
        verify(key, path)
        key, path = begin(h3, True)
        assert launch("paused-reuse")["instance"] == h3["instance"]
        assert read(path / "1/run-progress.json")["status"] == "paused"
        api(h3, "restart", {})
        h4 = until(
            lambda: (h if (h := running_host(workspace)) and h["instance"] != h3["instance"] else None), 70
        )
        verify(key, path)
        assert (profiles / "test.json").read_text() == "{}"
        key, path = begin(h4, limit=6)
        j = verify(key, path, "timeout")
        receipt = read(next((workspace / key / "checks").glob("arm*json")))
        print(
            "timeout receipt",
            {
                x: receipt.get(x)
                for x in (
                    "exit_code",
                    "timed_out",
                    "child_exit_code",
                    "forced",
                    "elapsed_seconds",
                    "cleanup_seconds",
                )
            },
        )
        assert receipt["exit_code"] == 124 and not receipt["forced"]
        from playwright.sync_api import sync_playwright

        with sync_playwright() as pw:
            b = pw.chromium.launch(executable_path="/usr/bin/chromium", args=["--no-sandbox"])
            page = b.new_page(viewport={"width": 1360, "height": 910})
            page.set_default_timeout(10000)
            errors = []
            page.on("pageerror", lambda e: errors.append(str(e)))
            page.goto(h4["url"])
            until(lambda: page.evaluate("window.labState?.()?.series?.length>0"), 10)
            page.evaluate("([s,j])=>openStudy(s,j,'overview')", [key, j["id"]])
            page.locator("#live-progress").filter(has_text="Истёк лимит").wait_for()
            print("UI", page.locator("#live-progress").inner_text()[:350])
            page.click("#analysis summary")
            with page.expect_download(timeout=20000) as ev:
                page.click("#pack-analysis")
            z = zipfile.ZipFile(ev.value.path())
            assert not z.testzip()
            for name, info in json.loads(z.read("manifest.json"))["files"].items():
                assert hashlib.sha256(z.read(name)).hexdigest() == info["sha256"]
            assert "Истёк лимит родителя" in z.read("report.md").decode()
            print("zip", len(z.namelist()))
            page.click('nav [data-page="new"]')
            page.click("[data-city-form]")
            page.click("#expand-city")
            page.fill("#city-limit", "175")
            page.on("dialog", lambda dialog: dialog.accept())
            page.click("#city-reset")
            assert page.input_value("#city-limit") == ""
            b.close()
            assert not errors, errors
        key, path = begin(h4, True)
        api(h4, "shutdown", {})
        until(lambda: not (workspace / "host.json").exists())
        verify(key, path)
        assert len(calls.read_text().splitlines()) == 6, calls.read_text()
        assert len(read(workspace / "queue.json")) == 4
        print("OK")
    finally:
        if h := running_host(workspace):
            try:
                api(h, "shutdown", {})
            except OSError:
                pass
        for proc in children:
            proc.wait(timeout=45)
        stream.close()
        print((root / "host.log").read_text(errors="replace")[-1700:])
        os.chdir(original)


if __name__ == "__main__":
    if not sys.platform.startswith("linux") or not Path("/usr/bin/chromium").exists():
        sys.exit("Требуются Linux, Playwright и /usr/bin/chromium.")
    if __debug__ is False:
        sys.exit("Запустите Python без флага -O.")
    before = Path.cwd()
    try:
        with tempfile.TemporaryDirectory() as root:
            main(Path(root).resolve())
    finally:
        os.chdir(before)
