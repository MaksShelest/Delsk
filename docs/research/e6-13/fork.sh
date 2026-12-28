#!/usr/bin/env bash
# Из корня репозитория. Все изменения ограничены новой распакованной копией.
set -euo pipefail
out="$1"
here="$(pwd)/docs/research/e6-13"
base=8936cc65a0067116d3bcbd3b9c3d5e93e580c3b8
mkdir "$out"
git archive "$base" | tar -xf - -C "$out"
agent="$out/src/Agents.Algorithmic/EntrepreneurV2"
cp "$here/Counterfactual.cs.txt" "$agent/Counterfactual.cs"
sed -i '/if (plan.Sector==null && (b.Industry!=null || b.Tick<plan.InvestAt)) return;/i\        Options.SetGoal(b,plan);' "$agent/Planning/LivingStrategy.cs"
grep -q 'Options.SetGoal' "$agent/Planning/LivingStrategy.cs"
cd "$out"
dotnet restore src/Research.Runner --locked-mode
dotnet build src/Research.Runner -c Release --no-restore -o runner
