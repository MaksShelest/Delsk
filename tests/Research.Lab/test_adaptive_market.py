"""Старые профили, ограничения поддержки, сопоставление чеков и промежуточный срез."""
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from research_catalog import BASIC, IDS
from research_lab import ROOT, expand, read, write
from research_lab_presets import new_lab_plan
from research_trading import Receipts, market_summary, snapshot, trading_tables


class AdaptiveMarketTests(unittest.TestCase):
    def test_basic_and_experimental_support_are_explicit(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder)
            base=read(ROOT/'config/vnext/economy.i4-mobile-equipment.json')
            rules=dict(version=1,industrialOpening=True,basicSupport=True,opening=dict(version=1))
            base['world']['rules']['startingSpecializations']=rules
            base['id']=new_lab_plan()['economy']
            source=root/'base.json'
            write(source,base)
            with patch('research_lab.economy_source',return_value=source):
                def resolve(**options):
                    return expand(dict(new_lab_plan(),**options),root)[2][0]
                self.assertEqual(len(BASIC),6)
                advanced=['electronics','machinery']
                self.assertEqual(set(IDS)-set(BASIC),set(advanced))
                self.assertNotIn('experimentalFullStart',resolve()['ordinary'])
                for invalid in [dict(industries=advanced),dict(experimentalFullStart='false'),
                                dict(advancedBuildingPriceMinor=0),dict(frozen=advanced*2)]:
                    with self.assertRaises(ValueError):
                        resolve(opening=invalid)
                full=dict(experimentalFullStart=True,advancedBuildingPriceMinor=250000)
                chosen=resolve(opening=dict(full,industries=advanced),marketStyles={'1':'off','2':'active'})
                self.assertEqual(250000,chosen['ordinary']['advancedBuildingPriceMinor'])
                self.assertTrue(chosen['ordinary']['experimentalFullStart'])
                self.assertEqual({'1':'off','2':'active'},chosen['controllers']['marketStyles'])
                for invalid in [{'1':'unknown'},{'8':'off'}]:
                    with self.assertRaises(ValueError):
                        resolve(marketStyles=invalid)
                rules.pop('basicSupport')
                write(source,base)
                old=resolve(economy='real-economy-v1-9',generations={'1':'V2R6311'},opening=dict(industries=advanced))
                self.assertEqual(set(advanced),set(old['ordinary']['availableIndustries']))
                with self.assertRaises(ValueError):
                    resolve(generations={'1':'V2R6311'},marketStyles={'1':'active'})
                with self.assertRaises(ValueError):
                    resolve(opening=full)

    def test_partial_collection_is_not_a_second_sale(self):
        receipts=Receipts()
        def event(kind,q,actor=2):
            receipts.observe(dict(type=kind,entityId=23,itemId='plank',quantity=q,amountMinor=420,reasonCode='8'),{'8':1},actor)
        event('ShopPurchase',3)
        event('ShopRevenue',3,1)
        event('GoodsCollected',1)
        def totals():
            return receipts.report({1:'woodworking',2:'dairy'})['links'][0]
        self.assertEqual(0,totals()['fulfilled'])
        self.assertEqual(1,totals()['collected'])
        event('GoodsCollected',2)
        self.assertEqual((1,1,420,3),tuple(totals()[k] for k in ('fulfilled','purchases','minor','collected')))
        self.assertFalse(receipts.pending)

    def test_partial_wait_is_weighted_by_actual_units(self):
        receipts=Receipts()
        def add(kind,tick,units):
            receipts.observe(dict(type=kind,tick=tick,entityId=23,itemId='plank',quantity=units,
                                  amountMinor=420,reasonCode='8'),{'8':1},2)
        add('ShopPurchase',100,4)
        add('GoodsCollected',106,1)
        add('GoodsCollected',110,2)
        r=receipts.report({1:'woodworking',2:'dairy'},125)
        p=r['links'][0]
        self.assertEqual((26,10,1,25),tuple(p[k] for k in ('waitUnitTicks','longestWait','remaining','oldest')))
        self.assertEqual(75,dict(trading_tables(receipts=r)[0]['rows'])['Получено единиц, %'])
        add('GoodsCollected',130,1)
        p=receipts.report({},130)['links'][0]
        self.assertEqual((56,30,0,None),tuple(p[k] for k in ('waitUnitTicks','longestWait','remaining','oldest')))

    def test_shelf_exposure_requires_an_observed_window(self):
        receipts=Receipts().report({})
        result=market_summary(receipts,0,{})
        self.assertNotIn('emptyPct',result)
        self.assertIsNone(result['sharePct'])
        market=dict(interval=50,fromExclusive=200,counts=[
            dict(goal='ShelfSample',stage='Stock',count=3),dict(goal='ShelfSample',stage='Empty',count=1)])
        diag=dict(shops=[dict(shelves=[dict(shelf=dict(open=True),units=3)])],market=market)
        result=market_summary(receipts,100,diag)
        self.assertEqual((25,50,1,3),tuple(result[k] for k in ('emptyPct','emptyShelfTicks','stocked','units')))
        self.assertIn('t200',trading_tables(summary=result)[0]['note'])
        market['omitted']=1
        self.assertNotIn('emptyPct',market_summary(receipts,100,diag))

    def test_missing_counter_is_not_zero(self):
        self.assertFalse(trading_tables(snapshot(dict(tick=30))))
        self.assertEqual(dict(tick=60,purchases=0),snapshot(dict(tick=60,trading=dict(purchases=0))))
