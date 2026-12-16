#!/usr/bin/env python3
"""Stage an isolated Developer project; never overwrite the ordinary client cache. Шелестов Максим Евгеньевич."""
import argparse, shutil, subprocess, sys
from pathlib import Path

p=argparse.ArgumentParser()
p.add_argument('--output',type=Path,required=True)
p.add_argument('--dotnet',default='dotnet')
p.add_argument('--refresh-locks',action='store_true')
p.add_argument('--with-lab',action='store_true',help='Stage a ready-to-run ResearchLab directory with a Release runner')
p.add_argument('--export-windows',action='store_true',help='Export a Windows Developer EXE using the staged project (debug export only)')
p.add_argument('--godot',default='godot',help='Godot 4.7.2 Mono executable for --export-windows')
a=p.parse_args()
root=Path(__file__).resolve().parents[1];out=a.output.resolve();stage=out/'source'
if stage==root or root.is_relative_to(stage) or stage.is_relative_to(root/'src'):
    p.error('Use a separate artifact directory')
if stage.exists():
    if not (stage/'.delsk-developer-stage').is_file():p.error('Refusing to replace a directory not created by this packager')
    shutil.rmtree(stage)
stage.mkdir(parents=True)
(stage/'.delsk-developer-stage').write_text('Generated Developer staging directory. Edit repository sources, not this copy.\n',encoding='utf-8')
names=set(subprocess.check_output(['git','ls-files','--cached','--others','--exclude-standard','-z'],cwd=root,text=True,encoding='utf-8').split('\0'))
for name in sorted(names):
    src=root/name
    if not src.is_file() or not (name.startswith(('src/','config/','scenarios/','docs/vnext/maps/')) or name in ('Directory.Build.props','Directory.Build.targets','global.json')):continue
    dest=stage/name;dest.parent.mkdir(parents=True,exist_ok=True);shutil.copyfile(src,dest)
project=stage/'src/Client.Godot/Delsk.Client.csproj'
# Godot invokes MSBuild again for ExportDebug without our command-line properties.
# Keep the flavour in this isolated tree so a later editor/export cannot silently drop it.
props=stage/'Directory.Build.props'
props.write_text(props.read_text(encoding='utf-8').replace('<PropertyGroup>',
    '<PropertyGroup>\n    <DelskDeveloper>true</DelskDeveloper>\n    <DelskDeveloperPackage>true</DelskDeveloperPackage>',1),encoding='utf-8')
godot_project=project.parent/'project.godot'
godot_project.write_text(godot_project.read_text(encoding='utf-8').replace('config/name="Delsk"','config/name="Delsk Developer"'),encoding='utf-8')
for label,command in [('restore',[a.dotnet,'restore',str(project),'-p:DelskDeveloper=true','-p:DelskDeveloperPackage=true','--disable-parallel','-m:1',*([] if a.refresh_locks else ['--locked-mode'])]),
                      ('build',[a.dotnet,'build',str(project),'-c','Debug','-p:DelskDeveloper=true','-p:DelskDeveloperPackage=true','--no-restore','--disable-build-servers','-m:1'])]:
    r=subprocess.run([sys.executable,str(root/'scripts/run_check.py'),'--name','developer-client-'+label,'--timeout','180','--log-directory',str(out/'checks'),'--',*command],cwd=stage)
    if r.returncode:raise SystemExit(r.returncode)
print('Developer project:',project.parent)
print('Build flavour: Developer; Debug/ExportDebug only. Menu -> Debug -> God mode.')
if a.with_lab:
    from research_lab_launch import build_inputs, write_build_stamp
    before = build_inputs()
    package = (out/'windows' if a.export_windows else out)/'ResearchLab'
    package.mkdir(parents=True, exist_ok=True)
    for name in ('config','scenarios','docs/vnext/maps','docs/vnext/data'):
        shutil.copytree(root/name, package/name, dirs_exist_ok=True)
    shutil.copyfile(root/'global.json', package/'global.json')
    scripts = package/'scripts'
    scripts.mkdir(exist_ok=True)
    for path in sorted((root/'scripts').iterdir()):
        if path.name.startswith('research_') and path.suffix in ('.py','.js','.css','.html') or path.name in (
            'run_research_series.py','run_check.py','analyze_paired_series.py','full_economy_metrics.py','verify_results.py'):
            shutil.copyfile(path, scripts/path.name)
    runner = package/'src/Research.Runner/bin/Release/net10.0'
    for label, command in [
        ('restore',[a.dotnet,'restore','src/Research.Runner/Research.Runner.csproj','--locked-mode','--disable-parallel','-m:1']),
        ('build',[a.dotnet,'build','src/Research.Runner/Research.Runner.csproj','-c','Release','--no-restore','--no-incremental','--disable-build-servers','-m:1']),
        ('publish',[a.dotnet,'publish','src/Research.Runner/Research.Runner.csproj','-c','Release','--no-build','-o',str(runner),'--disable-build-servers','-m:1']),
    ]:
        result = subprocess.run([sys.executable,str(root/'scripts/run_check.py'),'--name','research-lab-'+label,
                                 '--timeout','180','--log-directory',str(out/'checks'),'--',*command],cwd=root)
        if result.returncode:
            raise SystemExit(result.returncode)
    if not (runner/'Research.Runner.runtimeconfig.json').is_file():
        raise SystemExit('Missing published Research.Runner runtime configuration')
    write_build_stamp(runner/'runner-stamp.json', before, runner/'Research.Runner.dll', package)
    print('Research Lab components:', package)
    print('Requires Python 3.10+ and .NET Runtime 10. A source tree or SDK is unnecessary for this bundle.')
if a.export_windows:
    windows=out/'windows';windows.mkdir(parents=True,exist_ok=True)
    for label,limit,command in [
        ('import',180,[a.godot,'--headless','--path',str(project.parent),'--editor','--import']),
        ('export',240,[a.godot,'--headless','--path',str(project.parent),'--export-debug','Windows Probe',str(windows/'DelskDeveloper.exe')])]:
        name='developer-windows-'+label
        result=subprocess.run([sys.executable,str(root/'scripts/run_check.py'),'--name',name,'--timeout',str(limit),
            '--log-directory',str(out/'checks'),'--',*command],cwd=stage)
        if result.returncode:raise SystemExit(result.returncode)
        subprocess.run([sys.executable,str(root/'scripts/verify_platform_probe.py'),'--log-prefix',str(out/'checks'/name)],check=True)
    if not (windows/'DelskDeveloper.exe').is_file():raise SystemExit('Godot did not produce DelskDeveloper.exe')
    print('Windows Developer package:',windows)
    print('Keep the EXE, PCK and data directory together. Do not use --export-release for this project.')
