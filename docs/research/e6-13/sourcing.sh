#!/usr/bin/env bash
# Дополнительная проверка J. Меняются только два старых канала закупки.
set -euo pipefail
out="$1"
mkdir "$out"
git archive HEAD | tar -xf - -C "$out"
cd "$out"
market=src/Agents.Algorithmic/EntrepreneurV2/Market
sed -i 's/LocalTrade.TimeCost(/b.TimeCost(/g' "$market/WholesalePlanning.cs" "$market/MarketSourcing.cs"
dotnet restore src/Research.Runner --locked-mode
dotnet build src/Research.Runner -c Release --no-restore -o runner
