"""E5.3. Фикстура разных проекций одной попытки. Числа не являются игровым опытом."""
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'scripts'))
from research_analysis import Snapshot, required_files, series_progress
from research_health import simulation_health
from research_industry import COUNTS, LINES
from research_experiment import extract_run


def motion(kind, key, owner, **changes):
    return dict(kind=kind, id=key, owner=owner, position=dict(x=4, z=8), target=dict(x=3, z=1),
                reason='Moving', progress=14, conflicts=1, cycles=0, resolved=1, maxWait=2,
                worstTick=90, worstReason='TrafficWaiting', longWait=0, totalWait=2,
                waitTicks=0, episodeAttempts=0, warning=False) | changes


class RunDetailTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.run = self.root/'runs/arm-0-s42-r0/1'
        self.run.mkdir(parents=True)
        self.job = dict(id='arm-0-s42-r0', arm='arm-0', attempt=1, ticks=900, mode='hybrid', seed=42,
                        recording='normal', status='succeeded')
        self.meta = dict(id='fixture', plan=dict(ordinaryNpcCount=1, economy='ordinary-current'), job=self.job,
                         seriesProgress=series_progress([self.job, dict(status='queued')]))
        for name in required_files(self.job, self.meta['plan'], False):
            (self.run/name).write_bytes(b'{}' if name.endswith('.json') else b'')
        self.summary = dict(tick=900, stateHash='same', status='succeeded')
        self.write('summary', self.summary)
        self.write('run-progress', dict(startTick=0, tick=900, status='completed', ticksPerSecond30=0))
        self.rows('performance', [dict(tick=800, elapsedSeconds=10, status='running', ticksPerSecond30=42),
                                  dict(tick=900, elapsedSeconds=12, status='exporting', ticksPerSecond30=0)])
        self.write('scenario', dict(participants=[dict(id=2, cashMinor=20000)],
                   economy=dict(fleet=dict(models=[dict(id='car', name='Спутник')])),
                   recipes=[dict(outputItem='flour')],
                   startingSpecializationRoster=[dict(actorId=2, industryId='food')]))
        self.rows('economy-samples', [dict(tick=900, participants=[
            dict(actor=2, cashMinor=18000, capitalMinor=35000, goal='Supply', industrialXp=110)])])
        self.rows('events', [dict(tick=140, type='ParcelPurchased', actorId=2),
                             dict(tick=360, type='BuildingConstructed', actorId=2),
                             dict(tick=654, type='ProductionCompleted', actorId=dict(value=2), itemId='flour', quantity=5),
                             dict(tick=700, type='PurchaseCollected', actorId=4, entityId=912,
                                  itemId='flour', quantity=3, amountMinor=3000),
                             dict(tick=780, type='VehicleBoarded', actorId=2, entityId=110),
                             dict(tick=810, type='MovementArrived', actorId=2),
                             dict(tick=814, type='VehicleLeft', actorId=2),
                             dict(tick=838, type='PersonalEquipmentHarvestCompleted', actorId=2, entityId=120)])
        self.rows('ledger', [dict(tick=54, debitAccount=12, creditAccount=90, amountMinor=5500, reason='Construction'),
                             dict(tick=72, debitAccount=33, creditAccount=12, amountMinor=500, reason='DeliveryRefund'),
                             dict(tick=700, debitAccount=33, creditAccount=12, amountMinor=3000, reason='PickupPayment')])
        self.write('fleet', dict(vehicles=[dict(id=110, modelId='car', owner=2, cargoInventory=14),
                                           dict(id=120, modelId='miner', owner=2, cargoInventory=15)],
                                 purchases=[dict(vehicleId=110, tick=95), dict(vehicleId=120, tick=20)]))
        self.write('final-state', dict(tick=900, participants=[dict(id=2, accountId=12)],
                   accounts=[dict(id=12, balanceMinor=18000, availableMinor=13000)],
                   marketAllocations=[dict(id=912, seller=dict(value=2), buyer=dict(value=4))],
                   inventories=[dict(id=14, occupiedVolume=2, capacity=50), dict(id=15, occupiedVolume=50, capacity=50)],
                   equipment=[dict(id=120, ownerId=2, typeId='mining', storageId=15, completedCycles=9)],
                   enterprises=[dict(level=1, ownerId=2)]))
        self.diagnostic = dict(version=1, tick=900, stateHash='same', startingTick=0, motionStart=0,
            expansionQuotes=[dict(actor=2, quote=dict(building=dict(value=5), currentLevel=1, targetLevel=2, blockers=['NoMoney']))],
            units=[dict(id=5, actor=2, kind='workshop', reason='NoInputs', advancedTicks=220,
                        ticksByReason=dict(Working=220, NoInputs=420), idle=dict(byReason=dict(NoInputs=420), current=400, longest=400)),
                   dict(id=120, actor=2, kind='equipment', advancedTicks=14, personalTicks=3, reason='NoOutputSpace',
                        idle=dict(byReason=dict(NoOutputSpace=350), longestNoSpace=350, noSpace=350))],
            vehicles={'110': dict(automaticTrips=3, handlingTicks=29, idle=dict(byReason=dict(NoStaff=11)))},
            movement=dict(tick=900, objects=[motion('Pedestrian', 2, 2), motion('Vehicle', 120, 2, target=None, reason='Idle'),
                motion('Vehicle', 110, 2, reason='MutualWait', warning=True, longWait=1, waitTicks=320, maxWait=320,
                       totalWait=323, cycles=1, blockerKind='Pedestrian', blockerId=3, episodeAttempts=2)]))
        self.write('economy-diagnostics', self.diagnostic)
        (self.run/'agents.csv').write_bytes(b'tick,actor_id\n')

    def write(self, name, data):
        (self.run/(name+'.json')).write_text(json.dumps(data), encoding='utf-8')

    def rows(self, name, rows):
        (self.run/(name+'.jsonl')).write_text(''.join(json.dumps(row)+'\n' for row in rows), encoding='utf-8')

    def package(self):
        snapshot = Snapshot(self.root, self.meta, 1)
        stream = io.BytesIO()
        snapshot.package(stream)
        with zipfile.ZipFile(stream) as archive:
            index = json.loads(archive.read('manifest.json'))
            self.assertEqual('ready', index['reportState'], index['issues'])
            return index, archive.read('report.md').decode(), json.loads(archive.read('analysis.json'))

    def test_completed_attempt_pending_series_and_optional_omissions(self):
        (self.run/'unused.tmp').write_bytes(b'temporary')
        index, text, data = self.package()
        self.assertTrue(index['attemptComplete'])
        self.assertFalse(index['seriesProgress']['complete'])
        self.assertEqual('complete', index['packageState'])
        self.assertFalse(index['incomplete'])
        self.assertIn('model-study.json', index['optionalMissing'])
        self.assertTrue(any(path.endswith('unused.tmp') for path in index['excluded']))
        # Риск для экономики и полнота данных пакета независимы.
        self.assertEqual('risk', data['health']['quality'])
        for fact in ('NPC №2', 'ожидает 320 тиков', 'пешеход №3', 'эпизод 2', 'не хватает денег',
                     'накопителе до 350 тиков', '220/640', '654 / 700', 'основные причины простоя',
                     'вручную', '42 / нет данных'):
            self.assertIn(fact.lower(), text.lower())
        actor = data['participants'][0]
        self.assertEqual(0, actor['finance']['discrepancyMinor'])
        self.assertEqual(3000, actor['finance']['paidSalesMinor'])
        self.assertEqual(3, actor['finance']['productUnitsSold'])
        self.assertIn('продукция 3 ед. на 30,00', text)
        self.assertEqual({'flour': 5}, actor['production']['output'])
        self.assertEqual({'ParcelPurchased': 1, 'BuildingConstructed': 1}, actor['acquired'])
        self.assertEqual(13000, actor['availableMinor'])
        car, machine = data['vehicles']
        self.assertIn('Спутник (car)', text)
        self.assertEqual((3, 1, 29), (car['automaticTrips'], car['manualArrivals'], car['handlingTicks']))
        self.assertEqual((120, 20, 9, 50), (machine['id'], machine['acquiredTick'], machine['completedCycles'], machine['occupiedVolume']))
        self.assertEqual((1, 3, 14), (machine['personalHarvests'], machine['personalTicks'], machine['extractionTicks']))

    def test_missing_data_or_different_state_does_not_invent_zero(self):
        (self.run/'ledger.jsonl').unlink()
        self.write('economy-diagnostics', self.diagnostic | dict(stateHash='other'))
        index, text, data = self.package()
        self.assertTrue(index['incomplete'])
        self.assertTrue(index['attemptComplete'])
        self.assertIn('ledger.jsonl', index['missing'])
        self.assertTrue(any(path.endswith('economy-diagnostics.json') for path in index['unavailable']))
        self.assertIsNone(data['participants'][0]['finance'])
        self.assertIsNone(data['health']['counts'])
        self.assertNotIn('ожидает 320', text)

    def test_industrial_windows_in_markdown_zip_and_science_use_common_denominators(self):
        # У второго окна меньше тиков. Простое усреднение двух процентов даст неверный результат.
        def window(start, end, work, wage):
            elapsed = end-start
            row = dict.fromkeys(COUNTS, 0)
            line = dict.fromkeys(LINES, 0)
            line.update(lineTicks=elapsed, advancedTicks=work, enabledTicks=elapsed,
                        workPoints=50*work, openOrderTicks=work, openOrderAdvancedTicks=work)
            row.update(lineTicks=elapsed, advancedTicks=work, starvedTicks=elapsed-work, workPoints=50*work,
                       fullStaffTicks=elapsed*8, staffTicks=elapsed*4, workingTicks=work*4, retainedTicks=4*(elapsed-work),
                       productionStaffTicks=elapsed*4, productionWorkingTicks=work*4,
                       payrollMinor=wage*4*work, outputUnits=work//10, productSalesUnits=work//20, productSalesMinor=work*5,
                       idleReasons=dict(NoInputs=elapsed-work), idleCauses=dict(InputInTransit=elapsed-work),
                       lines={'5':line})
            return dict(startTick=start, endTick=end, populationTicks=elapsed*30, unemployedTicks=elapsed*26,
                        netRecruitment=0, openVacancyTicks=elapsed*2, fundedVacancyTicks=elapsed, actors={'2':row})
        records = [window(0,600,300,5), window(600,900,0,9)]
        records[0]['actors']['2'].update(serviceFundingMinor=200, serviceRefundMinor=30)
        self.write('services', dict(orders=[dict(id=11,customer=dict(value=2))],
                                    execution=dict(runs=[dict(order=11,paidMinor=150)])))
        upgrade = dict(actor=2, enterprise=5, fromLevel=1, targetLevel=2, priceMinor=40000, startTick=200, firstFundedTick=350)
        self.diagnostic.update(industrial=dict(windows=records, upgrades=[upgrade], stops={}), observedTicks=900)
        self.write('economy-diagnostics', self.diagnostic)
        _, text, data = self.package()
        details = data['industrial']
        self.assertIn('Рынок труда', text)
        self.assertIn('сырьё уже в пути', text)
        self.assertIn('33,33', text)
        self.assertEqual(150, details['upgrades'][0]['waitTicks'])
        self.assertIsNone(details['lines'][0]['contractPct'])
        self.assertEqual(100, details['lines'][0]['orderPct'])
        self.assertEqual(5, details['totals']['meanWageMinor'])
        self.assertEqual(25, details['totals']['unitsPerThousand'])
        self.assertEqual(1, details['totals']['fundedVacancies'])
        self.assertEqual(170, details['totals']['netServiceFundingMinor'])
        self.assertEqual(150, details['actors']['2']['servicePaidMinor'])
        self.assertEqual(0, details['totals']['logisticsMinor'])
        self.assertAlmostEqual(100/3, details['totals']['advancePct'])
        self.assertAlmostEqual(50/3, details['totals']['capacityPct'])
        self.assertAlmostEqual(200/3, details['totals']['starvedPct'])
        self.assertIsNone(details['windows'][1]['meanWageMinor'])
        metrics = ['advancePct','capacityPct','starvedPct','meanWageMinor','working','retained','servicePaidMinor']
        self.assertEqual({k:details['totals'][k] for k in metrics}, extract_run(self.run, metrics)['metrics'])
        self.write('measurement', dict(requestedTick=600, point=dict(tick=600, votingPending=False, fundedVacancies=4)))
        measured = extract_run(self.run, ['fundedVacancies'], measurement_tick=600)
        self.assertIsNone(measured['metrics']['fundedVacancies'])
        self.assertEqual(measured['finalMetrics']['fundedVacancies'], 1)
        for key in ('startTick', 'netRecruitment'):
            records[1][key] += 1
            self.write('economy-diagnostics', self.diagnostic)
            self.assertFalse(self.package()[2]['industrial'])
            self.assertIsNone(extract_run(self.run, metrics)['metrics']['working'])
            records[1][key] -= 1
        self.write('economy-diagnostics', self.diagnostic | dict(stateHash='other'))
        self.assertIsNone(extract_run(self.run, metrics)['metrics']['advancePct'])

    def test_paid_totals_stay_separate_when_sale_events_do_not_reconcile(self):
        self.rows('events', [dict(tick=700, type='DeliveryReceived', actorId=2,
                                  itemId='flour', quantity=5, amountMinor=3500)])
        _, _, data = self.package()
        finance = data['participants'][0]['finance']
        self.assertEqual(3000, finance['paidSalesMinor'])
        self.assertNotIn('productUnitsSold', finance)
        self.assertNotIn('productSalesMinor', finance)

    def test_inconsistent_measurements_and_csv_secrets(self):
        self.diagnostic['movement']['tick'] = 450
        self.write('economy-diagnostics', self.diagnostic)
        (self.run/'agents.csv').write_text('tick,actor_id,stock_units\n900,2,Bearer PRIVATE\n', encoding='utf-8')
        index, text, data = self.package()
        self.assertTrue(index['incomplete'])
        self.assertIsNone(data['participants'][0]['movement'])
        self.assertIsNone(data['vehicles'][0]['movement'])
        self.assertNotIn('PRIVATE', text)

    def test_removed_fleet_marked_unavailable(self):
        self.job['artifacts'] = ['fleet.json']
        (self.run/'fleet.json').unlink()
        index, _, data = self.package()
        self.assertIn('fleet.json', index['missing'])
        self.assertTrue(index['incomplete'])
        self.assertEqual(120, data['vehicles'][0]['id'])
        self.assertIsNone(data['participants'][0]['vehicles'])

    def test_driver_leaves_at_placement_and_legacy_line_tracks_only_one_vehicle(self):
        events = [dict(tick=140, type='VehicleAssigned', actorId=2, entityId=110, quantity=10),
                  dict(tick=310, type='VehicleBoarded', actorId=2, entityId=120),
                  dict(tick=322, type='MovementArrived', actorId=2),
                  dict(tick=330, type='EquipmentPlaced', actorId=2, entityId=120),
                  dict(tick=351, type='MovementArrived', actorId=2)]
        self.rows('events', events)
        # Прежняя версия не содержит индивидуальных счётчиков машин.
        self.diagnostic.pop('vehicles')
        self.diagnostic.pop('movement')
        self.write('economy-diagnostics', self.diagnostic)
        state = json.loads((self.run/'final-state.json').read_bytes())
        state['logistics'] = [dict(id=dict(value=10), vehicleId=110, completedTrips=8)]
        self.write('final-state', state)
        _, _, data = self.package()
        car, machine = data['vehicles']
        self.assertEqual((1, 8), (machine['manualArrivals'], car['automaticTrips']))
        # Если машину на линии меняли, её вклад восстановить невозможно.
        events.insert(0, dict(tick=2, type='VehicleAssigned', actorId=2, entityId=103, quantity=10))
        self.rows('events', events)
        _, _, data = self.package()
        self.assertIsNone(data['vehicles'][0]['automaticTrips'])

    def test_truncated_sample_does_not_claim_final_balances(self):
        self.rows('economy-samples', [dict(tick=880, participants=[dict(actor=2, cashMinor=22, capitalMinor=55)])])
        index, text, data = self.package()
        self.assertTrue(any(path.endswith('economy-samples.jsonl') for path in index['unavailable']))
        self.assertIsNone(data['participants'][0]['capitalMinor'])
        self.assertEqual(18000, data['participants'][0]['closingMinor'])

    def test_brief_and_restored_attempts_do_not_require_unwritten_files(self):
        brief = required_files(self.job | dict(recording='brief'), self.meta['plan'], False)
        self.assertNotIn('economy-samples.jsonl', brief)
        self.assertNotIn('economy-diagnostics.json', brief)
        self.assertIn('resolved-settings.json', brief)
        self.assertNotIn('resolved-settings.json', required_files(self.job, self.meta['plan'], True))

    def test_reissued_route_carries_unresolved_wait_into_a_new_attempt(self):
        vehicle = self.diagnostic['movement']['objects'][-1]
        vehicle.update(reason='RepeatedReplan', waitTicks=3, maxWait=82, waitSinceProgress=2162,
                       totalWait=2162, threshold=16, lastProgress=50, warning=True)
        health = simulation_health(self.summary, self.diagnostic, {})
        alert = ' '.join(health['alerts'])
        self.assertIn('ожидает 3 тиков', alert)
        self.assertIn('без продвижения 2162 тиков', alert)
        self.assertIn('продвижение t50', alert)

    def test_short_resolved_delays_and_economic_pauses_are_not_stalls(self):
        vehicle = self.diagnostic['movement']['objects'][-1]
        vehicle.update(reason='Moving', waitTicks=0, maxWait=2, warning=False, longWait=0)
        health = simulation_health(self.summary, self.diagnostic, {})
        self.assertEqual('complete', health['quality'])
        self.assertFalse(health['alerts'])
        self.assertTrue(health['routes'])
        self.assertTrue(health['downtime'])
        self.assertEqual(1, health['counts']['cycles'])
        vehicle['longWait'] = 1
        self.assertEqual('warning', simulation_health(self.summary, self.diagnostic, {})['quality'])
        self.assertEqual('limited', simulation_health(self.summary, {}, {})['quality'])
