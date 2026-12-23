"""Денежные потоки, выделение чеков и совместимость режимов."""
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from research_consumer import TradeReceipts,flows,household_market
from research_lab import ROOT,read,expand


class ConsumerTests(unittest.TestCase):
    def test_external_trade_and_transfers_are_distinct(self):
        def p(code,value):
            return dict(reason=code,minor=value,**{'from':'External','to':'Treasury'})
        city=dict(total=1450,initial=1000,externalIn=600,externalOut=150,error=0)
        data=flows(city,[p('CapitalDemandBudget',500),p('CapitalSettlement',200),p('RemotePay',100),
                         p('ImportPurchase',50),p('ConsumerImport',100),p('ShopPurchase',30),p('ResidentPurchase',12)])
        self.assertEqual(50,data['trade'])
        self.assertEqual(450,data['netExternal'])
        self.assertEqual(1150,data['localMoney'])
        self.assertEqual(42,data['localTurnover'])

    def test_receipts_and_restock_are_not_double_counted(self):
        receipts=TradeReceipts(dict(buildings=[dict(inputId=dict(value=123),kind='Shop')]))
        row=dict(itemId='milk',tick=100,quantity=2,amountMinor=10,entityId=123,commandId='deliver')
        for k in ('StockTransferred','StockTransferred','ResidentPurchase','ShelfSale','ConsumerImport'):
            receipts.observe(dict(row,type=k),3)
        self.assertEqual(1,receipts.owners[3]['storeTransfers'])
        self.assertEqual(4,receipts.owners[3]['storeUnits'])
        self.assertEqual(1,len(receipts.sales))
        data=dict(item='milk',demand=5,noMoney=1,noStock=0,tooDear=0,localUnits=2,importUnits=2,localMinor=10,importMinor=20)
        result,=household_market(dict(totals=[data]),receipts)
        self.assertEqual((1,.8,30),(result['sellers'],result['paidShare'],result['paidMinor']))
        with self.assertRaises(ValueError):
            list(household_market(dict(totals=[dict(data,demand=6)]),receipts))

    def test_illegal_mode_is_not_coerced(self):
        plan=read(ROOT/'docs/research/e6-7-5/plans/control.json')
        with tempfile.TemporaryDirectory() as work:
            for value in (None,'ordinary','FAST',0):
                with self.assertRaisesRegex(ValueError,'режим'):
                    expand(dict(plan,researchMode=value),Path(work))
