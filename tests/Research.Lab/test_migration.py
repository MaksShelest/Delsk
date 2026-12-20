import sys
import unittest
from pathlib import Path

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from research_migration import migration_rows


class MigrationTests(unittest.TestCase):
    def test_missing_is_unknown_and_balance_is_neither_shortage_nor_surplus(self):
        self.assertEqual([], list(migration_rows([{}, {'migration':None}])))
        checks = [dict(reason=reason, arrivals=int(reason=='Admitted'), workforce=41,
                       demand=43, employed=staff, threshold=33, funded=43)
                  for reason,staff in [('Admitted',33),('BelowEmployment',32)]]
        report, = migration_rows([dict(startTick=0,endTick=1000,migration=dict(
            checks=checks,steps=100,shortage=12,surplus=80))])
        self.assertEqual((1,1,1,32.5,12,80),tuple(report[k] for k in (
            'successes','arrivals','belowThreshold','eligibleEmployedMean','shortagePct','surplusPct')))
