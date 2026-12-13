#!/usr/bin/env bash
set -eu
d=$E44_DIR
dotnet build tests/Simulation.Tests -c Release --no-restore --disable-build-servers -m:1 -o "$d/unit"
for v in base events kits ledger; do
  cp "$d/$v/Simulation.Core.dll" "$d/unit/"
  timeout 240 dotnet "$d/unit/Simulation.Tests.dll" -noLogo -noColor \
    -class Simulation.Tests.FleetE1Tests -class Simulation.Tests.FleetTransferReviewTests \
    -class Simulation.Tests.DeliveryTests -class Simulation.Tests.LogisticsTests \
    -class Simulation.Tests.LogisticsReturnTests -class Simulation.Tests.CapitalDemandTests \
    -class Simulation.Tests.ControllerTests -class Simulation.Tests.CheckpointTests \
    -class Simulation.Tests.CommandsAndEconomyTests > "$d/unit-$v.log" 2>&1
  tail -3 "$d/unit-$v.log"
done
