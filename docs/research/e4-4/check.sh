#!/usr/bin/env bash
# Из корня репозитория, после сборки base и вариантов
set -eu
p=docs/research/e4-4
d=$E44_DIR
mkdir -p "$d/check"
cp "$p/Check.cs" "$p/Check.csproj" "$d/check/"
dotnet build "$d/check/Check.csproj" -c Release --disable-build-servers -m:1 -o "$d/verify"
for v in "$@"; do
  cp "$d/$v/Simulation.Core.dll" "$d/verify/"
  timeout 240 dotnet "$d/verify/Simulation.Tests.dll" "$E44_INPUT/t19000.json" "$E44_INPUT/t1000.json" 60 "$d/check-$v.json"
  cmp "$d/check-base.json" "$d/check-$v.json"
done
