"""Measured, exhaustive xUnit partitions; no test is disabled or assigned by timing at runtime.
Author: Шелестов Максим Евгеньевич.
"""
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass
from pathlib import Path
import time
import xml.etree.ElementTree as ET

INTEGRATION = tuple('Simulation.Tests.' + n for n in ('ControllerTests', 'StorageC1Tests', 'FoodChainTests', 'MapRuntimeTests'))
DEVELOPMENT = ('Simulation.Tests.DevelopmentD2Tests', 'Simulation.Tests.ExpansionD2Tests')

@dataclass(frozen=True)
class Partition:
    name: str
    include: tuple[str, ...] = ()
    exclude: tuple[str, ...] = ()

    def matches(self, name):
        return (not self.include or name in self.include) and name not in self.exclude

    def filters(self):
        return [v for flag, names in (('-class', self.include), ('-class-', self.exclude)) for name in names for v in (flag, name)]

# Separate existing long-running physical and model scenarios without changing any test or deadline.
PHYSICAL = tuple('Simulation.Tests.'+name for name in (
    'EconomicCycleTests','CommandsAndEconomyTests','TimingAndMarketTests','LandAndContentTests','LaborTests',
    'EquipmentTests','CheckpointTests','MarketTests','PickupTests','DeliveryTests','CapitalDemandTests',
    'ElectionTests','StoppedElectionTests','SupportTests','LogisticsTests','LogisticsUpgradeTests',
    'LogisticsQueueTests','LogisticsReturnTests','OwnStorageTests','OwnProductionTests','InboundTests',
    'PhysicalResourcesTests','PhysicalMapTests','PhysicalAutomationTests','VolumeContractTests',
    'TravelTests','ManualHarvestTests','DemolitionC2Tests','WorkshopD1Tests'))
MODELS = tuple('Simulation.Tests.'+name for name in (
    'EntrepreneurTests','EconomicPlanningTests','EconomicRecoveryTests','IndustrialOpeningTests','AdaptiveMarketTests','EnterpriseFlowTests','EnterpriseReviewTests','EnterpriseTests','AdvisoryModelTests',
    'HybridControllerTests','ModelRuntimeTests','ModelIntentTests','OllamaAdapterTests','OrdinaryModelTests',
    'BallotModelTests','StrategicPlanningTests','DifficultyTests','HiringEconomicsTests','NegotiationPolicyTests','BaselineTests'))
PRODUCTION = ('Simulation.Tests.ProductionD3Tests',)
START = ('Simulation.Tests.ProductionD3StartTests',)
FLEET = ('Simulation.Tests.FleetE1Tests', 'Simulation.Tests.FleetTransferReviewTests')
FLEET_STOCK = ('Simulation.Tests.FleetE1StockTests',)
ROAD_HISTORY = ('Simulation.Tests.RoadHistoryE2Tests',)
ROADS = ('Simulation.Tests.RoadE2Tests',)
TRAFFIC = ('Simulation.Tests.RoadTrafficE2Tests',)
ROAD_FREIGHT = ('Simulation.Tests.RoadFreightE2Tests',)
BILLING_TIMING = tuple("Simulation.Tests."+n for n in ("BillingPenaltyE3Tests","BillingBoundaryE3Tests","BillingPauseE3Tests","BillingReceiptE3Tests","BillingRoundingE3Tests","BillingTrafficE3Tests"))
BILLING = ("Simulation.Tests.BillingE3Tests",)
BILLING_DISTRIBUTION = ("Simulation.Tests.BillingDistributionE3Tests",)
SERVICES=("Simulation.Tests.ServiceF1Tests","Simulation.Tests.ServiceRightsF1Tests","Simulation.Tests.ServiceCompetitionF1Tests")
UX=("Simulation.Tests.CityMapG2Tests","Simulation.Tests.CityExperienceG2Tests","Simulation.Tests.WorldProportionsG2Tests")
NPC=tuple("Simulation.Tests."+n for n in ("NpcEconomyG1Tests","NpcDeliveryG1Tests","NpcProductionG1Tests","NpcInfrastructureG1Tests","NpcRecoveryG1Tests","NpcCheckpointG1Tests"))
RUNS=tuple("Simulation.Tests."+n for n in ("ServiceF2Tests","ServiceSettlementF2Tests","ServiceControlF2Tests","ServicePointsF2Tests","ServiceGoodsF2Tests"))
H2=("Simulation.Tests.H2StorageTests","Simulation.Tests.H2MovementTests","Simulation.Tests.H2VehicleMovementTests","Simulation.Tests.H2RoadStagesTests","Simulation.Tests.H2HighwayCarTests","Simulation.Tests.H2HighwayTruckTests","Simulation.Tests.H2RoadSceneTests","Simulation.Tests.H2ServiceMovementTests","Simulation.Tests.H2TrafficSafetyTests","Simulation.Tests.H2FreightMovementTests","Simulation.Tests.H2ExtractionMovementTests","Simulation.Tests.H2DirectionalEtaTests","Simulation.Tests.H2RoadChangeTests")
H3=("Simulation.Tests.H3ExportTests","Simulation.Tests.CompactH3Tests","Simulation.Tests.HorizonH3Tests","Simulation.Tests.H3CompactServiceTests","Simulation.Tests.H3RiverServiceTests","Simulation.Tests.H3DistrictServiceTests","Simulation.Tests.H3DistrictSettlementTests","Simulation.Tests.H3DistrictReplayTests","Simulation.Tests.H3RoadSceneTests")
I1=tuple('Simulation.Tests.'+n for n in ('I1WalkingTests','I1TrafficSafetyTests','I1IntegrationTests','I1OffroadVehicleTests','I1DirtVehicleTests','I1RoadVehicleTests','I1HighwayVehicleTests','I1HighSpeedSafetyTests','I1RoadTractorTests','I1HighwayTractorTests'))
I2=tuple('Simulation.Tests.'+n for n in ('I2LegacyControlTests','I2SteeringTests','I2SafetyTests','I2IntegrationTests','I2NativeFixtureTests','I2HighSpeedTests','I2LaneTrafficTests'))
I3=tuple("Simulation.Tests."+n for n in ("I3PositioningTests","I3WorkTests","I3AccessTests","I3CompactMapTests","I3RiverMapTests","I3DistrictMapTests","I3DistrictReplayTests"))
I4=tuple("Simulation.Tests."+n for n in ("MobileEquipmentI4Tests","MobileEquipmentI4SafetyTests","MobileEquipmentI4NpcTests","I4CompactYardTests","I4RiverYardTests","I4DistrictSmallYardTests","I4DistrictLargeYardTests"))
ROAD_LOADS = tuple('Simulation.Tests.' + name for name in (
    'OldRoadTests', 'OldRoadLoads', 'UpgradedRoadLoads', 'LegacyRoadLoads'))
INDUSTRY = ('Simulation.Tests.Industry17Tests',)
PRODUCTION_FLOW = ('Simulation.Tests.ProductionFlowTests','Simulation.Tests.FreeTradeTests')
CITY=tuple('Simulation.Tests.'+name for name in ('CommerceTests','Economy115Tests','ConsumerMarketTests','ResearchModeTests','LivingCityTests','CityMovementTests','IncomeTaxTests','SellerChoiceTests'))
SUPPLY=tuple('Simulation.Tests.'+name for name in ('SupplyTests','SupplyTransportTests','PlantWearTests','IntegratedSupplyTests','IntegratedKitTests','ProductionPlannerTests','IndustrialBoundaryTests','DelayedManufacturingTests','LivingEconomyTests','LivingScenarios','SlowManufacturingTests','PairedPlantScenarios','IndustrialSalesScenarios','ComponentSalesScenario','IndustrialProgressionTests','PortfolioTests','CityDevelopmentTests','MaintenanceLotTests'))
ADVANCED_CHAIN = ('Simulation.Tests.AdvancedChainTests',)
PARTITIONS = (Partition('', exclude=ADVANCED_CHAIN + SUPPLY + CITY + INDUSTRY + PRODUCTION_FLOW + ROAD_LOADS + I4 + I3 + I2 + I1 + H3 + H2 + UX + NPC + RUNS + SERVICES + BILLING_TIMING + BILLING + BILLING_DISTRIBUTION + ROAD_HISTORY + ROADS + TRAFFIC + ROAD_FREIGHT + INTEGRATION + DEVELOPMENT + PRODUCTION + START + FLEET + FLEET_STOCK + PHYSICAL + MODELS), Partition('-integration', include=INTEGRATION), Partition('-d2', include=DEVELOPMENT), Partition('-d3', include=PRODUCTION), Partition('-d3-start', include=START), Partition('-e1', include=FLEET), Partition('-e1-stock', include=FLEET_STOCK), Partition('-physical', include=PHYSICAL), Partition('-models', include=MODELS), Partition('-e2-history',include=ROAD_HISTORY), Partition('-e2-roads',include=ROADS), Partition('-e2-traffic',include=TRAFFIC), Partition('-e2-freight',include=ROAD_FREIGHT),Partition('-f1-services',include=(SERVICES[0],)),Partition('-f1-rights',include=(SERVICES[1],)),Partition('-f1-competition',include=(SERVICES[2],)),Partition('-e3-accounts',include=BILLING),Partition('-e3-distribution',include=BILLING_DISTRIBUTION),*(Partition('-e3-timing-'+str(n),include=(name,)) for n,name in enumerate(BILLING_TIMING)))

PARTITIONS += (Partition('-advanced-chain',include=ADVANCED_CHAIN),)
PARTITIONS += (Partition('-city',include=CITY),)
PARTITIONS += (Partition('-production-flow', include=PRODUCTION_FLOW),)
PARTITIONS += (Partition('-industry17',include=INDUSTRY),)
PARTITIONS += tuple(Partition('-e2-loads-' + str(n), include=(name,)) for n, name in enumerate(ROAD_LOADS))
PARTITIONS+=tuple(Partition("-g2-"+str(n),include=(name,)) for n,name in enumerate(UX))
PARTITIONS+=tuple(Partition("-g1-"+str(n),include=(name,)) for n,name in enumerate(NPC))
PARTITIONS+=tuple(Partition("-f2-"+str(n),include=(name,)) for n,name in enumerate(RUNS))

PARTITIONS+=tuple(Partition('-h2-'+str(n),include=(name,)) for n,name in enumerate(H2))
PARTITIONS+=tuple(Partition('-h3-'+str(n),include=(name,)) for n,name in enumerate(H3))

PARTITIONS+=tuple(Partition('-i2-'+str(n),include=(name,)) for n,name in enumerate(I2))

PARTITIONS+=tuple(Partition('-i1-'+str(n),include=(name,)) for n,name in enumerate(I1))

PARTITIONS+=tuple(Partition('-i3-'+str(n),include=(name,)) for n,name in enumerate(I3))

PARTITIONS+=tuple(Partition('-i4-'+str(n),include=(name,)) for n,name in enumerate(I4))

PARTITIONS+=tuple(Partition('-supply-'+str(n),include=(name,)) for n,name in enumerate(SUPPLY))

def selected_partitions(suite='all'):
    if suite not in ('all','previous','roads','billing','services','runs','npc','ux','h2','h3','i1','i2','i3','i4','supply'):raise ValueError('Unknown suite')
    return tuple(p for p in PARTITIONS if suite=='all' or suite=='supply' and p.name.startswith('-supply-') or suite=='i4' and p.name.startswith('-i4-') or suite=='i3' and p.name.startswith('-i3-') or suite=='i2' and p.name.startswith('-i2-') or suite=='i1' and p.name.startswith('-i1-') or suite=='h3' and p.name.startswith('-h3-') or suite=='h2' and p.name.startswith('-h2-') or suite=='ux' and p.name.startswith('-g2-') or suite=='npc' and p.name.startswith('-g1-') or suite=='runs' and p.name.startswith('-f2-') or suite=='services' and p.name.startswith('-f1-') or suite=='roads' and p.name.startswith('-e2-') or suite=='billing' and p.name.startswith('-e3-') or suite=='previous' and not p.name.startswith(('-e2-','-e3-','-f1-','-f2-','-g1-','-g2-','-h2-','-h3-','-i1-','-i2-','-i3-','-i4-','-supply-')))

def supply_partitions(group):
    # Все группы состоят из полных классов. Долгие повторы комплекта идут отдельно.
    parts = selected_partitions('supply')
    if group not in ('production', 'flow'):
        raise ValueError('Unknown supply group')
    production = {'ProductionPlannerTests', 'IndustrialBoundaryTests', 'DelayedManufacturingTests',
                  'SlowManufacturingTests', 'LivingEconomyTests', 'IndustrialProgressionTests'}
    return tuple(p for p in parts if (p.include[0].split('.')[-1] in production) == (group == 'production'))


def run_suite(check, dotnet, assembly, output, prefix='tests', timeout=120, suite='all', *, workers=1, supply_group=None):
    """All future classes enter the base partition. Reject skips, failures and overlaps in actual TRX."""
    output = Path(output)
    reports = []
    seen = set()
    def execute(part):
        path = output / ('tests' + part.name + '.trx')
        # New I1 long-road fixtures build121 paid cells in three saved profiles.
        # Existing ordinary120/Developer180 limits remain unchanged.
        limit=max(timeout, {'-i2-5':300,'-i1-5':180,'-i1-6':300,'-i1-7':180,'-i1-8':240,'-i1-9':300}.get(part.name,0))
        start = time.monotonic()
        print(f"Starting {prefix}{part.name} (limit {limit}s)", flush=True)
        check(prefix + part.name, limit, [dotnet, str(assembly), '-noColor', '-noLogo', '-parallelMode', 'none', *part.filters(), '-result-trx', str(path)])
        print(f"Finished {prefix}{part.name} in {time.monotonic()-start:.1f}s", flush=True)
        return part, path

    # Параллельны только независимые процессы со своими логами и TRX. Проверяем
    # пропуски и пересечения в исходном порядке по всем результатам вместе.
    if supply_group and suite != 'supply':
        raise ValueError('Supply group requires supply suite')
    parts = supply_partitions(supply_group) if supply_group else selected_partitions(suite)
    if workers == 1:
        completed = map(execute, parts)
    else:
        with ThreadPoolExecutor(max_workers=workers) as pool:
            completed = list(pool.map(execute, parts))
    for part, path in completed:
        root = ET.parse(path).getroot()
        counters = next(e for e in root.iter() if e.tag.endswith('Counters')).attrib
        passed = int(counters['passed'])
        if not passed or int(counters['failed']) or int(counters.get('notExecuted', 0)):
            raise SystemExit('Incomplete test partition: ' + part.name)
        classes = {e.attrib['id']: next(m for m in e.iter() if m.tag.endswith('TestMethod')).attrib['className'].split(',')[0] for e in root.iter() if e.tag.endswith('UnitTest')}
        results = [e for e in root.iter() if e.tag.endswith('UnitTestResult')]
        identities = {e.attrib['testId'] for e in results}
        if len(results) != passed or len(identities) != passed or identities & seen or any(not part.matches(classes[e.attrib['testId']]) for e in results):
            raise SystemExit('Invalid or overlapping test partition: ' + part.name)
        seen |= identities
        reports.append(dict(file=path.name, passed=passed))
    return reports
