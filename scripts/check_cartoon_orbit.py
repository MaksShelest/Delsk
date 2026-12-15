#!/usr/bin/env python3
"""Isolated Godot .NET world appearance and camera probe (Linux with DISPLAY)."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--godot", required=True, type=Path)
    parser.add_argument("--output", type=Path, default=Path("artifacts/cartoon-orbit"))
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--without-pack", action="store_true")
    mode.add_argument("--without-cartoon-2", action="store_true", help="Keep 1.0, simulate missing 2.0")
    mode.add_argument("--cartoon-2", action="store_true", help="Render both versions, UI and Long Tract benchmarks")
    mode.add_argument("--studio", action="store_true", help="Open the interactive object gallery")
    parser.add_argument("--evidence", action="store_true", help="Also render views, 120 film frames and benchmarks")
    options = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    out = options.output.resolve()
    out.mkdir(parents=True, exist_ok=True)
    godot = options.godot.resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="delsk-orbit-") as temp:
        stage = Path(temp)
        exclusions = ["bin", "obj", ".godot"]
        if options.without_pack:
            exclusions.append("cartoon_refresh")
        if options.without_cartoon_2:
            exclusions.append("cartoon_2")
        for folder in ["src", "config", "scenarios", "docs/vnext/maps"]:
            shutil.copytree(root / folder, stage / folder, ignore=shutil.ignore_patterns(*exclusions))
        for name in ["global.json", "Directory.Build.props", "Directory.Build.targets", "NuGet.Config", "nuget.config"]:
            if (root / name).exists():
                shutil.copy2(root / name, stage / name)
        client = stage / "src/Client.Godot"
        for name in ("CartoonProbe.cs", "CartoonGallery.cs"):
            shutil.copy2(root / "tests/Client.Probes" / name, client)
        scene = (client / "Playfield.tscn").read_text().replace("Playfield", "CartoonProbe")
        (client / "CartoonProbe.tscn").write_text(scene)
        env = dict(os.environ, XDG_DATA_HOME=str(stage / "data"), XDG_CONFIG_HOME=str(stage / "config-local"),
                   XDG_CACHE_HOME=str(stage / "cache"),
                   DELSK_VIS_PROBE_DATA=str(stage / "data/godot/app_userdata/Delsk"))

        def check(name, seconds, *cmd):
            subprocess.run([sys.executable, root / "scripts/run_check.py", "--name", name,
                            "--timeout", str(seconds), "--log-directory", out, "--", *cmd],
                           cwd=stage, env=env, check=True)

        def probe(name, marker, *args):
            dest = out / name
            dest.mkdir(exist_ok=True)
            check(name, 360, godot, "--path", client, "--rendering-method", "gl_compatibility",
                  "--resolution", "1280x720", "--audio-driver", "Dummy", "--disable-vsync",
                  "res://CartoonProbe.tscn", "--", "--output", dest, *args)
            log = "".join((out / f"{name}.{s}.log").read_text(errors="replace") for s in ("stdout", "stderr"))
            if marker not in log or "ERROR:" in log:
                raise RuntimeError(f"Check {name} logs in {out}")

        check("restore", 180, "dotnet", "restore", client, "--locked-mode", "--disable-parallel", "-m:1")
        check("build", 180, "dotnet", "build", client, "--no-restore", "--disable-build-servers", "-m:1")
        check("import", 120, godot, "--headless", "--path", client, "--editor", "--import", "--quit")
        if options.studio:
            subprocess.run([godot, "--path", client, "--rendering-method", "gl_compatibility",
                            "--resolution", "1280x720", "--audio-driver", "Dummy",
                            "res://CartoonProbe.tscn", "--", "--output", out, "--studio"],
                           cwd=stage, env=env, check=True)
            return
        if options.cartoon_2:
            for name, args in [("before", ["--refresh"]), ("after", [])]:
                probe(name, "GALLERY OK", "--study", *args)
                probe(name + "-cost", "BENCH map", "--study", "--bench", *args)
            probe("legacy", "GALLERY OK", "--study", "--legacy", "--views=map,center")
            probe("studio", "STUDIO OK", "--study", "--controls")
            probe("long-tract", "TRACT UI OK", "--study", "--play", "--touch-controls")
            return
        if options.without_cartoon_2:
            probe("fallback", "1.0 OK", "--study", "--fallback")
            return
        if options.without_pack:
            probe("fallback", "FALLBACK OK", "--ui", "--missing", "--touch-controls")
            return
        probe("ui", "UI OK", "--ui", "--touch-controls")
        probe("restart", "RESTART OK", "--ui", "--restart", "--touch-controls")
        probe("verify", "VERIFY OK", "--verify", "--refresh")
        if options.evidence:
            for name, args in [("current", []), ("refresh", ["--refresh"])]:
                probe(name, "SHOT start", *args)
                probe(name + "-cost", "BENCH", "--bench", *args)
            probe("gallery", "SHOT woodland-map", "--refresh", "--gallery")
            probe("film", "FILM 120", "--refresh", "--film")


if __name__ == "__main__":
    main()
