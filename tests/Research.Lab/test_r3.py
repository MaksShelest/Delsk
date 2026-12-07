"""Проверки исследовательских срезов и статистики R3."""
import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'scripts'))
from research_experiment import extract_run


class MeasurementTests(unittest.TestCase):
    def test_exact_tick_and_phases_never_fill_missing_with_final(self):
        with tempfile.TemporaryDirectory() as temporary:
            folder = Path(temporary)
            def store(path, body):
                (folder / path).write_text(json.dumps(body), encoding='utf-8')
            store('summary.json', {'tick': 10000})
            store('public-economy.json', {'capitalMinor': 10000})
            point = dict(tick=600, votingPending=False, politicalMode='Competitive',
                         cityCapitalMinor=925, industrialXp=88, maximumProductionLevel=1)
            final = dict(tick=10000, politicalMode='Sandbox', firstVictoryTick=1200,
                         sandboxStartedTick=1200, competitiveTicks=1200, sandboxTicks=8800)
            fields = ('cityCapitalMinor', 'industrialXp', 'maximumProductionLevel')
            store('measurement.json', dict(requestedTick=600, point=point, final=final))
            result = extract_run(folder, fields, measurement_tick=600)
            self.assertEqual({'cityCapitalMinor': 925, 'industrialXp': 88, 'maximumProductionLevel': 1}, result['metrics'])
            self.assertEqual(10000, result['finalMetrics']['cityCapitalMinor'])
            self.assertEqual('Competitive', result['measurementMode'])
            self.assertEqual(final, result['politicalPhases'])
            for missing in (None, point | {'tick': 599}, point | {'votingPending': True}):
                store('measurement.json', dict(requestedTick=600, point=missing, final=final))
                result = extract_run(folder, fields, measurement_tick=600)
                self.assertEqual(dict.fromkeys(fields), result['metrics'])
                self.assertIsNone(result['measurementMode'])


class PairedSignTests(unittest.TestCase):
    def test_two_differences_change_strength_of_evidence_between_methods(self):
        from research_statistics import paired
        contrast = paired({17: 0, 18: 0}, {17: -475.51, 18: -462.28})
        self.assertAlmostEqual(.00898, contrast['pValue'], places=5)
        self.assertEqual(.5, contrast['signTest']['pValue'])
        self.assertTrue(contrast['smallSample'])

    def test_ties_missing_pairs_and_negative_measurements(self):
        from research_statistics import paired
        contrast = paired({17: -20, 18: -10, 42: -5}, {17: -20, 18: None, 43: 0})
        self.assertEqual(1, contrast['pairs'])
        self.assertEqual([18], contrast['missingSeeds'])
        self.assertEqual({'leftOnly': [42], 'rightOnly': [43]}, contrast['unpairedSeeds'])
        self.assertEqual(1, contrast['signTest']['ties'])
        self.assertIsNone(contrast['signTest']['pValue'])
        self.assertIsNone(contrast['pValue'])
