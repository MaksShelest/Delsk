"""CI boundaries: preserve exhaustive tests and refuse stale or incomplete import caches.
Author: Шелестов Максим Евгеньевич.
"""
from pathlib import Path
import json
import subprocess
import sys
import hashlib
import tempfile
import unittest
import xml.etree.ElementTree as ET

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from reuse_godot_imports import reuse
from test_partitions import PARTITIONS, CITY, INDUSTRY, INTEGRATION, DEVELOPMENT, PHYSICAL, MODELS, FLEET, FLEET_STOCK, ROADS, TRAFFIC, ROAD_FREIGHT, ROAD_HISTORY, ROAD_LOADS, UX, NPC, RUNS, SERVICES, BILLING, BILLING_DISTRIBUTION, BILLING_TIMING, H2, H3, I1, I2, I3, I4, SUPPLY, selected_partitions, run_suite

class CheckReceiptTests(unittest.TestCase):
    def test_closed_console_preserves_success_and_failure_codes(self):
        runner = Path(__file__).resolve().parents[2] / 'scripts/run_check.py'
        with tempfile.TemporaryDirectory() as folder:
            for exit_code in (0, 7):
                name = f'closed-console-{exit_code}'
                with subprocess.Popen([sys.executable, str(runner), '--name', name, '--log-directory', folder,
                                       '--', sys.executable, '-c', f'raise SystemExit({exit_code})'],
                                      stdout=subprocess.PIPE, stderr=subprocess.PIPE) as process:
                    process.stdout.close()
                    self.assertEqual(exit_code, process.wait(timeout=12))
                    self.assertEqual(b'', process.stderr.read())
                receipt = json.loads((Path(folder)/f'{name}.json').read_text(encoding='utf-8'))
                self.assertEqual(exit_code, receipt['exit_code'])

class PartitionsTests(unittest.TestCase):
    def test_every_class_including_future_and_developer_has_exactly_one_partition(self):
        for name in (*CITY,*INDUSTRY,*INTEGRATION,*DEVELOPMENT,*PHYSICAL,*MODELS,*FLEET,*FLEET_STOCK,*ROADS,*TRAFFIC,*ROAD_FREIGHT,*ROAD_HISTORY,*ROAD_LOADS,*SERVICES,*RUNS,*UX,*NPC,*BILLING,*BILLING_DISTRIBUTION,*BILLING_TIMING,*H2,*H3,*I1,*I2,*I3,*I4,*SUPPLY,'Simulation.Tests.FutureNewTests','Simulation.Tests.Developer.DeveloperToolsTests'):
            self.assertEqual(sum(p.matches(name) for p in PARTITIONS),1,name)

    def test_disjoint_jobs_preserve_every_partition_and_deadlines(self):
        old=set(selected_partitions('previous'));roads=set(selected_partitions('roads'));billing=set(selected_partitions('billing'));services=set(selected_partitions('services'));runs=set(selected_partitions('runs'));npc=set(selected_partitions('npc'));ux=set(selected_partitions('ux'));new=roads|billing|services|runs|npc|ux
        self.assertTrue(set(ROAD_LOADS) <= {c for part in roads for c in part.include})
        self.assertTrue(ux);self.assertFalse(ux&(roads|billing|services|runs|npc))
        self.assertTrue(npc);self.assertFalse(npc&(roads|billing|services|runs));self.assertTrue(runs);self.assertFalse(runs&(roads|billing|services));self.assertFalse(roads&billing);self.assertTrue(billing)
        self.assertTrue(services);self.assertFalse(services&(roads|billing))
        h2=set(selected_partitions('h2'));self.assertTrue(h2);self.assertFalse(h2&(old|new))
        self.assertEqual({c for p in h2 for c in p.include},set(H2))
        h3=set(selected_partitions('h3'));self.assertTrue(h3);self.assertFalse(h3&(old|new|h2))
        self.assertEqual({c for p in h3 for c in p.include},set(H3))
        i1=set(selected_partitions('i1'));self.assertTrue(i1);self.assertFalse(i1&(old|new|h2|h3))
        self.assertEqual({c for p in i1 for c in p.include},set(I1))
        i2=set(selected_partitions('i2'));self.assertTrue(i2);self.assertFalse(i2&(old|new|h2|h3|i1))
        self.assertEqual({c for p in i2 for c in p.include},set(I2))
        i3=set(selected_partitions('i3'));self.assertTrue(i3);self.assertFalse(i3&(old|new|h2|h3|i1|i2))
        self.assertEqual({c for p in i3 for c in p.include},set(I3))
        i4=set(selected_partitions('i4'));self.assertTrue(i4);self.assertFalse(i4&(old|new|h2|h3|i1|i2|i3))
        self.assertEqual({c for p in i4 for c in p.include},set(I4))
        from test_partitions import supply_partitions
        supply=set(selected_partitions('supply'))
        flow, production = map(lambda g: set(supply_partitions(g)), ('flow','production'))
        self.assertTrue(flow and production)
        self.assertFalse(flow & production)
        self.assertEqual(supply, flow | production)
        self.assertEqual({c for p in supply for c in p.include},set(SUPPLY))
        portfolio=[p for p in PARTITIONS if p.matches('Simulation.Tests.PortfolioTests')]
        self.assertEqual(len(portfolio),1)
        self.assertIn(portfolio[0],flow)
        self.assertTrue({'Simulation.Tests.LivingEconomyTests','Simulation.Tests.LivingScenarios'} <= set(SUPPLY))
        self.assertFalse(supply&(old|new|h2|h3|i1|i2|i3|i4))
        self.assertFalse(old&new);self.assertEqual(old|new|h2|h3|i1|i2|i3|i4|supply,set(PARTITIONS))
        self.assertTrue(new)
        models = next(p for p in old if p.name == '-models')
        for cls in ('EntrepreneurTests', 'EnterpriseFlowTests', 'EnterpriseReviewTests', 'AdvisoryModelTests'):
            self.assertTrue(models.matches('Simulation.Tests.' + cls), cls)
        industry = {p for p in old if p.name == '-industry17'}
        self.assertEqual([p.include for p in industry], [('Simulation.Tests.Industry17Tests',)])
        city = {p for p in old if p.name == '-city'}
        self.assertEqual([p.include for p in city], [tuple('Simulation.Tests.' + name for name in
            ('CommerceTests', 'Economy115Tests', 'ConsumerMarketTests', 'ResearchModeTests', 'LivingCityTests', 'CityMovementTests', 'IncomeTaxTests', 'SellerChoiceTests'))])
        advanced = {p for p in old if p.name == '-advanced-chain'}
        self.assertEqual([p.include for p in advanced], [('Simulation.Tests.AdvancedChainTests',)])
        self.assertEqual(len(old - industry - city - advanced), 10)
        self.assertEqual([p.include for p in old if p.name == '-production-flow'], [('Simulation.Tests.ProductionFlowTests','Simulation.Tests.FreeTradeTests')])

    def test_all_actual_theory_rows_count_and_bad_result_is_rejected(self):
        with tempfile.TemporaryDirectory() as folder:
            def write(name,timeout,cmd):
                target=Path(cmd[-1]); part=next(p for p in PARTITIONS if name=='tests'+p.name)
                cls=part.include[0] if part.include else 'Simulation.Tests.FutureNewTests'
                root=ET.Element('TestRun');defs=ET.SubElement(root,'TestDefinitions');results=ET.SubElement(root,'Results')
                for n in range(2):
                    identity=cls+str(n);unit=ET.SubElement(defs,'UnitTest',id=identity);ET.SubElement(unit,'TestMethod',className=cls)
                    ET.SubElement(results,'UnitTestResult',testId=identity)
                ET.SubElement(ET.SubElement(root,'ResultSummary'),'Counters',passed='2',failed='0',notExecuted='0')
                ET.ElementTree(root).write(target)
            reports=run_suite(write,'dotnet','assembly',folder)
            self.assertEqual(sum(p['passed'] for p in reports),2*len(PARTITIONS))
            previous=run_suite(write,'dotnet','assembly',folder,suite='previous')
            self.assertEqual(previous,run_suite(write,'dotnet','assembly',folder,suite='previous',workers=2))
            def wrong(name,timeout,cmd):
                write(name,timeout,cmd);p=Path(cmd[-1]);root=ET.parse(p);next(e for e in root.iter() if e.tag=='Counters').set('notExecuted','1');root.write(p)
            with self.assertRaisesRegex(SystemExit,'Incomplete'):run_suite(wrong,'dotnet','assembly',folder)
            def duplicate(name,timeout,cmd):
                write(name,timeout,cmd)
                if name=='tests':return
                path=Path(cmd[-1]);root=ET.parse(path);key='Simulation.Tests.FutureNewTests0'
                next(e for e in root.iter() if e.tag=='UnitTest').set('id',key)
                next(e for e in root.iter() if e.tag=='UnitTestResult').set('testId',key);root.write(path)
            with self.assertRaisesRegex(SystemExit,'overlapping'):run_suite(duplicate,'dotnet','assembly',folder)
            with self.assertRaisesRegex(SystemExit,'overlapping'):
                run_suite(duplicate,'dotnet','assembly',folder,suite='previous',workers=2)
            with self.assertRaisesRegex(SystemExit,'Incomplete'):
                run_suite(wrong,'dotnet','assembly',folder,suite='previous',workers=2)

class ImportCacheTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory();self.addCleanup(self.temp.cleanup);self.root=Path(self.temp.name);self.source=self.root/'source';self.target=self.root/'target'
        for path in [self.source,self.target]:
            (path/'art').mkdir(parents=True);(path/'art/icon.svg').write_text('<svg/>')
        self.cache=self.source/'.godot/imported/icon.svg-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.ctex';self.cache.parent.mkdir(parents=True);self.cache.write_bytes(b'imported texture')
        self.cache.with_suffix('.md5').write_text('source_md5="'+hashlib.md5(b'<svg/>',usedforsecurity=False).hexdigest()+'"\n')
        (self.source/'art/icon.svg.import').write_text('[remap]\npath="res://.godot/imported/icon.svg-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.ctex"\n[deps]\nsource_file="res://art/icon.svg"\n')

    def test_identical_assets_reuse_only_resources_and_leave_developer_assemblies_intact(self):
        binary=self.target/'.godot/mono/temp/bin/Debug/Simulation.Developer.dll';binary.parent.mkdir(parents=True);binary.write_bytes(b'developer')
        report=reuse(self.source,self.target)
        self.assertEqual(len(report['assets']),1);self.assertEqual(binary.read_bytes(),b'developer')
        self.assertEqual((self.target/'.godot/imported/icon.svg-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.ctex').read_bytes(),b'imported texture')
        self.assertTrue((self.target/'art/icon.svg.import').is_file())

    def test_verification_is_read_only_and_rejects_unimported_assets(self):
        before={p.relative_to(self.source):p.read_bytes() for p in self.source.rglob('*') if p.is_file()}
        report=reuse(self.source,self.source,verify_only=True)
        self.assertTrue(report['verifyOnly']);self.assertEqual(len(report['assets']),1)
        self.assertEqual(before,{p.relative_to(self.source):p.read_bytes() for p in self.source.rglob('*') if p.is_file()})
        (self.source/'art/not-imported.wav').write_bytes(b'raw audio')
        with self.assertRaisesRegex(ValueError,'Missing import metadata'):reuse(self.source,self.source,verify_only=True)
        with self.assertRaisesRegex(ValueError,'Missing import metadata'):reuse(self.source,self.target)
        self.assertFalse((self.target/'art/icon.svg.import').exists())

    def test_changed_source_refuses_cache_before_copying_anything(self):
        (self.target/'art/icon.svg').write_text('changed')
        with self.assertRaisesRegex(ValueError,'differs'):reuse(self.source,self.target)
        self.assertFalse((self.target/'.godot/imported').exists())

    def test_source_changed_after_import_is_rejected_even_if_stage_matches(self):
        for base in (self.source,self.target):(base/'art/icon.svg').write_text('<svg>new</svg>')
        with self.assertRaisesRegex(ValueError,'Stale import'):reuse(self.source,self.target)

    def test_missing_cached_binary_is_fatal(self):
        self.cache.unlink()
        with self.assertRaisesRegex(ValueError,'Missing'):reuse(self.source,self.target)

    def test_wrong_source_metadata_and_empty_cache_are_fatal(self):
        (self.source/'art/icon.svg.import').write_text('source_file="res://another.svg"')
        with self.assertRaisesRegex(ValueError,'Invalid import source'):reuse(self.source,self.target)
        (self.source/'art/icon.svg.import').unlink()
        with self.assertRaisesRegex(ValueError,'Missing import metadata'):reuse(self.source,self.target)

if __name__=='__main__':unittest.main()
