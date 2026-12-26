"""Испытания разработчика отдельно от автономных стартов."""
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import os,subprocess,sys
OUT=Path(sys.argv[1]).resolve()
OUT.mkdir(exist_ok=True,parents=True)
DLL=Path('tests/Simulation.Tests/bin/developer/Debug/net10.0/Simulation.Tests.dll').resolve()
CASES=['partner','porter','upgraded','independent','linked','local','manual']+[f'woodworking:{n}:1:saw_planks' for n in range(1,6)]+[
    'woodworking:2:1:assemble_furniture','woodworking:2:1:saw_planks+assemble_furniture',
    'woodworking:3:1:saw_planks+assemble_windows','woodworking:4:2:assemble_furniture_v2',
    'woodworking:5:1:assemble_furniture','woodworking:5:2:assemble_furniture_v2',
    'woodworking:5:3:assemble_furniture_v3','materials:2:1:make_glass',
    'metallurgy:3:1:smelt_steel+roll_sheet','metallurgy:2:1:smelt_copper+draw_wire',
    'food:1:1:mill_flour+bake_bread','food:3:1:mill_flour+make_sugar+bake_milk',
    'dairy:1:1:make_cheese','dairy:3:1:make_cream','chemical:1:1:make_coke',
    'chemical:3:1:make_plastic','machinery:1:1:assemble_motor','machinery:3:1:make_spare+assemble_drive',
    'electronics:3:1:make_chip+make_board+make_controller','electronics:4:1:make_chip+make_board+make_electronics',
    'machinery:3:1:make_spare+assemble_drive:4:capital','electronics:3:1:make_prochip:4:capital',
    'electronics:3:1:make_prochip']+[f'woodworking:1:1:saw_planks:{n}' for n in range(1,4)]

def check(case):
    name=case.replace(':','-')
    with (OUT/(name+'.log')).open('w') as stream:
        r=subprocess.run(['dotnet',DLL,'-class','Simulation.Tests.IndustrialTrial','-noColor','-noLogo','-parallelMode','none',
            '-result-trx',OUT/(name+'.trx')],env=dict(os.environ,DELSK_PROGRESS_CASE=case,DELSK_E6711=str(OUT)),
            stdout=stream,stderr=subprocess.STDOUT)
    print(case,r.returncode,flush=True)
    return r.returncode==0
with ThreadPoolExecutor(max_workers=int(os.environ.get('JOBS',2))) as pool:
    passed=list(pool.map(check,sys.argv[2:] or CASES))
if not all(passed):
    raise SystemExit(1)
