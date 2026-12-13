#!/usr/bin/env bash
set -eu
p=docs/research/e4-4
d=$E44_DIR
export TRACE_DLL
TRACE_DLL=$(find "$d/tools" -name Microsoft.Diagnostics.Tracing.TraceEvent.dll -print -quit)
export TRACE_PATH=$(dirname "$TRACE_DLL")
mkdir -p "$d/parser"
cp "$p/Trace.cs" "$p/Trace.csproj" "$d/parser/"
dotnet build "$d/parser/Trace.csproj" -c Release --disable-build-servers -m:1 -o "$d/decode"
timeout 180 dotnet "$d/decode/Trace.dll" "$d/trace.nettrace" "$d/trace.json" "$d/samples.json"
