"""Собирает отдельную тестовую сцену Godot вне обычного клиента."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT=Path(__file__).resolve().parents[1]


def check(godot,scenario,target):
    client=target/'src'/'Client.Godot'
    for f in ('Directory.Build.props','Directory.Build.targets','global.json'):
        shutil.copy2(ROOT/f,target/f)
    for name in ('config','scenarios','docs/vnext/maps','src'):
        shutil.copytree(ROOT/name,target/name,dirs_exist_ok=True,
            ignore=shutil.ignore_patterns('bin','obj','.godot','TestResults'))
    shutil.copy2(ROOT/'tests/Client.Probes/DelegationProbe.cs',client)
    (client/'DelegationProbe.tscn').write_text('''[gd_scene load_steps=2 format=3]
[ext_resource type="Script" path="res://DelegationProbe.cs" id="1"]
[node name="Delegation" type="Control"]
script=ExtResource("1")
''')
    for cmd in [
        ['dotnet','restore','Delsk.Client.csproj','--locked-mode','--disable-parallel','-m:1'],
        ['dotnet','build','Delsk.Client.csproj','-c','Debug','--no-restore','-m:1'],
        [godot,'--headless','--path',client,'--editor','--import']]:
        subprocess.run(cmd,cwd=client,check=True,timeout=600)
    run=subprocess.run([godot,'--headless','--path',client,'res://DelegationProbe.tscn','--',scenario],
        cwd=client,capture_output=True,text=True,timeout=120)
    print(run.stdout,run.stderr)
    run.check_returncode()
    profile=json.loads(scenario.read_bytes()).get('economyProfileId')
    growth=profile in ('real-economy-v1-18','real-economy-v1-19','real-economy-v1-20','real-economy-v1-21')
    if profile=='real-economy-v1-21':
        assert run.stdout.count('V18 checkpoint OK')==2
    if profile=='real-economy-v1-20':
        assert run.stdout.count('V17 checkpoint OK')==2
    if profile=='real-economy-v1-19':
        assert run.stdout.count('V16 checkpoint OK')==2
    assert 'ERROR:' not in run.stderr and run.stdout.count('V11–V14 menu and checkpoint OK')==2
    if growth:
        assert run.stdout.count('V15 checkpoint OK')==2
    assert run.stdout.count('shop and population OK' if growth else 'StopPlan OK')==2


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('--godot',required=True)
    p.add_argument('--scenario',type=Path,required=True,help='scenario.json подготовленного запуска P или обычного старта 1.18–1.21')
    p.add_argument('--output',type=Path)
    args=p.parse_args()
    if args.output:
        args.output.mkdir(parents=True,exist_ok=True)
        check(args.godot,args.scenario.resolve(),args.output.resolve())
    else:
        with tempfile.TemporaryDirectory() as work:
            check(args.godot,args.scenario.resolve(),Path(work))
