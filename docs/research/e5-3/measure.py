"""Локальная парная проверка в Linux. Запускать из корня с двумя сборками Release."""
import argparse
import json
from pathlib import Path
import resource
import subprocess
import tempfile
import time

# Сборка во временном каталоге с одной зависимостью, той же DLL, что у Runner.
PROGRAM = """
using System.Diagnostics;
using System.IO.Compression;
using Simulation.Core;

using var f = File.OpenRead(args[0]);
using var reader = new StreamReader(new GZipStream(f,CompressionMode.Decompress));
var e = SimulationEngine.FromCheckpointJson(reader.ReadToEnd());
long tick = e.Tick;
long sequence = e.EventsSince(0).Last().Sequence;
string start = e.ComputeStateHash();
e.Step();
string h = e.ComputeStateHash();
var process = Process.GetCurrentProcess();
var clock = Stopwatch.StartNew();
var cpu = process.TotalProcessorTime;
var step = TimeSpan.Zero;
var hash = TimeSpan.Zero;
for (var i=0; i<200; i++)
{
    long mark = Stopwatch.GetTimestamp();
    e.Step();
    step += Stopwatch.GetElapsedTime(mark);
    mark = Stopwatch.GetTimestamp();
    h = e.ComputeStateHash();
    hash += Stopwatch.GetElapsedTime(mark);
}
var elapsed = clock.ElapsedMilliseconds;
var cpuMs = (process.TotalProcessorTime-cpu).TotalMilliseconds;
var entries = e.EventsSince(sequence);
var trips = entries.Count(x => x.Type == "LogisticsTripCompleted");
var cells = entries.Count(x => x.Type == "TrafficCellEntered");
Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {
    tick,start,end=e.Tick,h,trips,cells,elapsed,cpuMs,stepMs=step.TotalMilliseconds,
    hashMs=hash.TotalMilliseconds,peakMiB=process.PeakWorkingSet64/1048576 }));
"""
PROJECT = """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings><OutputType>Exe</OutputType>
  </PropertyGroup>
  <ItemGroup><Reference Include="Simulation.Core">
    <HintPath>$(CoreDll)</HintPath>
  </Reference></ItemGroup>
</Project>"""


def seconds():
    r = resource.getrusage(resource.RUSAGE_CHILDREN)
    return r.ru_utime+r.ru_stime


def measure(options, root):
    (root/'Pair.csproj').write_text(PROJECT)
    (root/'Program.cs').write_text(PROGRAM)
    subprocess.run(['dotnet','build','-c','Release',f'-p:CoreDll={options.before.resolve()}/Simulation.Core.dll',
                    '--disable-build-servers'],cwd=root,check=True)
    records = []
    order = ['before','after']
    if options.index:
        order.insert(1,'index')
    for key in order+order[::-1]:
        directory = getattr(options, key).resolve()
        target = root/'bin/Release/net10.0'
        (target/'Simulation.Core.dll').write_bytes((directory/'Simulation.Core.dll').read_bytes())
        late = json.loads(subprocess.check_output(['dotnet',target/'Pair.dll',options.world]))
        if key == 'index':
            records.append(dict(version=key,late=late))
            continue
        result = root/f'trial-{len(records)}.json'
        started = time.monotonic()
        cpu = seconds()
        study = '--study-e52' if key=='before' else '--study-e53'
        subprocess.run(['dotnet',directory/'Research.Runner.dll',study,'scenarios/vnext/compact-valley-i6c8c.json',
                        options.profile,'42','3','1000','ordinary','full',result],check=True)
        elapsed = round(1000*(time.monotonic()-started))
        cpu_ms = round(1000*(seconds()-cpu))
        run = json.loads(result.read_text())
        full = {k:run[k] for k in ('ticks','hash','commands','ms','peakMiB','profileSha')}
        records.append(dict(version=key,late=late,full=full,processMs=elapsed,processCpuMs=cpu_ms))
        options.out.write_text(json.dumps(records,indent=2)+'\n')
        print(key,late['tick'],late['cpuMs'],cpu_ms,flush=True)
    assert len({r['late']['start'] for r in records})==1
    # Правка движения может дать дополнительные поездки. Индексы сами по себе не должны менять результат.
    for variants in (('before','index'), ('after',)):
        assert len({r['late']['h'] for r in records if r['version'] in variants})==1
    for field in ('commands','hash','profileSha'):
        assert len({r['full'][field] for r in records if 'full' in r})==1


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ('before','after','world','profile','out'):
        parser.add_argument(name, type=Path)
    parser.add_argument('--index',type=Path)
    with tempfile.TemporaryDirectory() as working:
        measure(parser.parse_args(),Path(working))
