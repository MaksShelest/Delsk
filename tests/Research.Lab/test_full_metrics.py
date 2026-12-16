"""Settlement examples for F/G metrics. Toy export inputs test aggregation, not natural play.
Author: Шелестов Максим Евгеньевич.
"""
import json,sys,tempfile,unittest
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from full_economy_metrics import measure
class FullMetricsTests(unittest.TestCase):
 def example(self,balances,ledger,services=None,allocations=None,billing=None):
  self.tmp=tempfile.TemporaryDirectory();self.addCleanup(self.tmp.cleanup);p=Path(self.tmp.name)
  def write(n,v):(p/n).write_text(json.dumps(v))
  write('scenario.json',dict(participants=[dict(id=1,cashMinor=1000),dict(id=2,cashMinor=100)],items=[],buildingTypes=[]))
  write('summary.json',dict(status='succeeded'))
  write('final-state.json',dict(tick=2,participants=[dict(id=i,accountId=i+100) for i in [1,2]],accounts=[dict(id=i+100,balanceMinor=balances[i-1]) for i in [1,2]],buildings=[],inventories=[],marketAllocations=allocations or [],deliveryContracts=[]))
  write('public-economy.json',dict(participants=[dict(actor=i,capitalMinor=balances[i-1]) for i in [1,2]]))
  if services is not None:write('services.json',services)
  if billing is not None:write('billing.json',billing)
  (p/'ledger.jsonl').write_text('\n'.join(json.dumps(dict(tick=t,debitAccount=d,creditAccount=c,amountMinor=a,reason=r)) for t,d,c,a,r in ledger)+'\n')
  (p/'events.jsonl').write_text('');(p/'agents.csv').write_text('tick,actor_id,busy,goal\n');(p/'labor.csv').write_text('tick,group_id,headcount,ready\n')
  return p
 def test_service_payment_is_not_escrow_funding_or_goods_payment(self):
  p=self.example([840,170],[(1,101,900,100,'ServiceFunding:7'),(2,900,102,40,'ServicePayment:7'),(2,900,101,20,'ServiceRefund:7'),(1,101,901,80,'MarketEscrow'),(2,901,102,30,'PickupPayment')],dict(orders=[dict(id=7,state='Completed',escrowAccount=900,customer=1,quote=dict(terms=dict(vehicleId=5)))],execution=dict(runs=[dict(paidMinor=40,delivered=5,lateRefundMinor=0)])),[dict(escrowAccount=901,buyer=1,seller=2)])
  r=measure(p)['fullEconomy'];self.assertEqual(40,r['actors']['2']['serviceRevenueMinor']);self.assertEqual(30,r['actors']['2']['salesRevenueMinor']);self.assertEqual(70,r['actors']['2']['operatingReceiptResultMinor']);self.assertEqual(-70,r['actors']['1']['operatingReceiptResultMinor']);self.assertEqual({},r['unclassifiedActorCashMinor'])
 def test_road_paid_principal_and_penalty_are_costs_unpaid_debt_is_not_cash(self):
  p=self.example([880,190],[(1,101,900,100,'RoadPrincipal:1'),(1,900,102,90,'RoadRevenue:1'),(1,900,0,10,'RoadRevenue:1'),(2,101,0,20,'RoadPenalty:1')],billing=dict(invoices=[dict(principalRemaining=200,penaltyRemaining=40)]))
  r=measure(p)['fullEconomy'];self.assertEqual(-120,r['actors']['1']['operatingReceiptResultMinor']);self.assertEqual(90,r['actors']['2']['roadRevenueMinor']);self.assertEqual(200,r['roadDebtPrincipalMinor'])
 def test_named_service_driver_wages_are_not_free(self):
  p=self.example([965,100],[(1,101,0,35,'ServiceDriverWages:8')]);r=measure(p)['fullEconomy'];self.assertEqual(-35,r['actors']['1']['operatingReceiptResultMinor']);self.assertEqual(35,r['actors']['1']['wagesMinor'])
 def test_unbilled_road_accrual_is_not_forgotten_or_counted_twice(self):
  p=self.example([1000,100],[])
  (p/'personal-accounts.json').write_text(json.dumps([dict(actor=2,personal=dict(debtMinor=20,accruedMinor=7,escrowMinor=0))]))
  r=measure(p)['fullEconomy']['actors']['2'];self.assertEqual(27,r['roadLiabilityMinor']);self.assertEqual(-27,r['operatingAfterRoadDebtMinor']);self.assertEqual(0,r['operatingReceiptResultMinor'])
 def test_missing_cash_flow_is_rejected_instead_of_fabricating_profit(self):
  p=self.example([999,100],[])
  with self.assertRaises(ValueError):measure(p)
 def test_unclassified_cash_is_reported_and_does_not_enter_profit_comparison(self):
  p=self.example([900,100],[(1,101,0,100,'NewUnclassifiedCost')]);r=measure(p);self.assertEqual({'NewUnclassifiedCost':100},r['fullEconomy']['unclassifiedActorCashMinor']);self.assertIsNone(r['npcOperatingReceiptResultMinor'])
 def test_handling_investment_is_cash_capex_not_repeated_operating_cost(self):
  p=self.example([700,100],[(1,101,0,100,'VehicleHandlingKit'),(2,101,0,200,'LoadingPlatformUpgrade')]);r=measure(p)['fullEconomy']
  self.assertEqual(300,r['actors']['1']['cashCapitalSpendingMinor']);self.assertEqual(0,r['actors']['1']['operatingReceiptResultMinor']);self.assertEqual({},r['unclassifiedActorCashMinor'])
 def test_handcart_is_classified_as_an_investment(self):
  p=self.example([900,100],[(1,101,0,100,'HandcartPurchase')])
  full=measure(p)['fullEconomy']
  self.assertEqual(100,full['actors']['1']['cashCapitalSpendingMinor'])
  self.assertEqual(0,full['actors']['1']['operatingReceiptResultMinor'])
  self.assertFalse(full['unclassifiedActorCashMinor'])
 def test_observed_experience_respects_profile_and_specialized_thresholds(self):
  p=self.example([1000,100],[])
  scenario=json.loads((p/'scenario.json').read_text())
  scenario['economy']=dict(development=dict(expansionXp=[4000,10000,22000,40000],starterExpansionXp=200))
  (p/'scenario.json').write_text(json.dumps(scenario))
  grants=[dict(owner=2,industry=industry,source='Production',xp=700,tick=1) for industry in ('food','metallurgy')]
  grants.append(dict(owner=2,industry='metallurgy',source='Delivery',xp=3300,tick=2))
  (p/'development.json').write_text(json.dumps(dict(grants=grants)))
  unlock=measure(p)['fullEconomy']['industryUnlockTicks']
  self.assertEqual(1,unlock['2:food']['2'])
  self.assertEqual(2,unlock['2:metallurgy']['2'])
  self.assertIsNone(unlock['2:metallurgy']['3'])
 def test_provincial_parcel_grant_and_purchase_stay_outside_operations(self):
  export = self.example([1000,100], [(1,0,101,60000,'ProvincialParcelGrant'), (2,101,0,60000,'ParcelPurchase')])
  result = measure(export)['fullEconomy']
  actor = result['actors']['1']
  self.assertEqual(60000,actor['provincialGrantsMinor'])
  self.assertEqual(60000,actor['cashCapitalSpendingMinor'])
  self.assertEqual(0,actor['operatingReceiptResultMinor'])
  self.assertEqual({},result['unclassifiedActorCashMinor'])
 def test_b1_import_is_paid_at_terminal_and_uncollected_stock_is_separate(self):
  p=self.example([600,100],[(1,101,0,400,'ImportPurchase')]);state=json.loads((p/'final-state.json').read_text());state['inventories']=[dict(id=200,ownerId=1,capacity=100,occupiedVolume=1,stock=[dict(itemId='steel',quantity=1)])];(p/'final-state.json').write_text(json.dumps(state))
  (p/'production-content.json').write_text(json.dumps(dict(pickups=[dict(owner=1,inventory=200)])))
  (p/'events.jsonl').write_text(json.dumps(dict(type='ImportPurchased',actorId=1,entityId=200,tick=1,itemId='steel',quantity=4))+'\n')
  f=measure(p)['fullEconomy'];self.assertEqual(400,f['actors']['1']['importCostMinor']);self.assertEqual(-400,f['actors']['1']['operatingReceiptResultMinor']);self.assertEqual({'steel':4},f['importsPurchasedByItem']);self.assertEqual({'steel':3},f['importsNetRemovedFromPickupsByItem']);self.assertEqual({},f['unclassifiedActorCashMinor'])
 def test_overflow_uses_real_cargo_volume(self):
  p=self.example([1000,100],[]);s=json.loads((p/'scenario.json').read_text());s['items']=[dict(id='wood',unitVolume=2)];(p/'scenario.json').write_text(json.dumps(s));state=json.loads((p/'final-state.json').read_text());state['inventories']=[dict(id=200,ownerId=1,capacity=20,occupiedVolume=20,stock=[],overflow=[dict(itemId='wood',quantity=7)])];(p/'final-state.json').write_text(json.dumps(state));f=measure(p)['fullEconomy'];self.assertEqual(14,f['overflowVolume']);self.assertEqual({'wood':7},f['overflowUnitsByItem'])
