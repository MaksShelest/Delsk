#!/usr/bin/env bash
set -eu
# Выборка регрессии E6.5 после сборки решения Release.
dotnet tests/Simulation.Tests/bin/Release/net10.0/Simulation.Tests.dll -noColor -noLogo -parallelMode none -class ActiveClockTests \
  -class Simulation.Tests.IndustrialOpeningTests \
  -class Simulation.Tests.EconomyCatalogTests \
  -class Simulation.Tests.FreeTradeTests \
  -class Simulation.Tests.StartingSpecializationsI6C8BTests \
  -class Simulation.Tests.ProvincialSupportI6C8CTests \
  -class Simulation.Tests.EconomicRecoveryTests \
  -class Simulation.Tests.EconomicPlanningTests \
  -class Simulation.Tests.LabEconomyProfileTests \
  -class Simulation.Tests.OrdinaryNewGameTests \
  -class Simulation.Tests.EntrepreneurTests \
  -class Simulation.Tests.HybridControllerTests \
  -class Simulation.Tests.CheckpointTests \
  -class Simulation.Tests.CommandsAndEconomyTests \
  -class Simulation.Tests.RealEconomyTests \
  -class Simulation.Tests.RealEconomyOperationsTests -class Simulation.Tests.AdaptiveMarketTests -class Simulation.Tests.ContinuousSupplyTests
