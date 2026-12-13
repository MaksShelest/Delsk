#!/usr/bin/env bash
set -eu
p=docs/research/e4-4
d=$E44_DIR
mkdir -p "$d/cost"
cp "$p/Cost.cs" "$d/cost/Check.cs"
cp "$p/Check.csproj" "$d/cost"
dotnet build "$d/cost/Check.csproj" -c Release --disable-build-servers -m:1 -o "$d/probe"
for v in "$@"; do
  cp "$d/$v/Simulation.Core.dll" "$d/probe/"
  timeout 120 dotnet "$d/probe/Simulation.Tests.dll" "$E44_INPUT/t19000.json" "$d/cost-$v.json"
done
