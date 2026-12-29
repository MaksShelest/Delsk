#!/usr/bin/env bash
# Отдельная сборка для измерений. Сравнить её выходы с обычным продолжением.
set -euo pipefail
stage="$1"
source_save="$2"
result="$3"
revision=add329ab0a314dbf1f53ac6e04ad9bd0b095b980
mkdir "$stage"
git archive "$revision" | tar -xf - -C "$stage"
python3 - "$stage" <<'PY'
from pathlib import Path
import sys
root=Path(sys.argv[1])/'src/Agents.Algorithmic/EntrepreneurV2'
scopes={
    'Market/ShopDevelopment':['Review','Relist'],
    'Market/ShopPolicy':['Review','Offer','Demand'],
    'Enterprise/Assortment':['Generate','Rotate'],
    'Planning/ExistingCapacity':['CapacityBlocked','FollowUp'],
    'Planning/PersonalTransport':['Plan'],
    'Planning/CollectionRoute':['Try'],
    'Commerce/PickupRoutes':['Purchase','Paid'],
}
names=[]
for stem,methods in scopes.items():
    path=(root/stem).with_suffix('.cs')
    text=path.read_text()
    for method in methods:
        index=text.index(' '+method+'(Business b,') if ' '+method+'(Business b,' in text else text.index(' '+method+'(Business b)')
        location=text.index('\n    {\n',index)+7
        text=text[:location]+f'        using var elapsed612=new Diagnostic612({len(names)});\n'+text[location:]
        names.append(path.stem+'.'+method)
    path.write_text(text)
(root/'Diagnostic612.cs').write_text('''using System.Diagnostics;
using System.Threading;
namespace Agents.Algorithmic;

internal readonly struct Diagnostic612(int index) : IDisposable
{
    private static readonly string[] Names=[NAMES];
    private static readonly long[] Calls=new long[Names.Length], Ticks=new long[Names.Length];
    private readonly long _start=Stopwatch.GetTimestamp();

    static Diagnostic612()
    {
        AppDomain.CurrentDomain.ProcessExit+=(_,_)=>{
            using var output=new System.IO.StreamWriter(Environment.GetEnvironmentVariable("DELSK_TIME612")!);
            output.WriteLine("method,calls,timerTicks,frequency");
            for (int n=0;n<Names.Length;n++)
                output.WriteLine($"{Names[n]},{Calls[n]},{Ticks[n]},{Stopwatch.Frequency}");
        };
    }

    public void Dispose()
    {
        Interlocked.Add(ref Ticks[index],Stopwatch.GetTimestamp()-_start);
        Interlocked.Increment(ref Calls[index]);
    }
}
'''.replace('NAMES',','.join('"'+n+'"' for n in names)))
PY
(
  cd "$stage"
  dotnet restore src/Research.Runner --locked-mode
  dotnet build src/Research.Runner -c Release --no-restore -o runner
)
export DELSK_TIME612="$result/profile.csv"
python3 docs/research/e6-12/run.py "$result" H --ticks 42000 --interval 0 --load "$source_save" \
   --dll "$stage/runner/Research.Runner.dll" --revision "$revision-timers"
