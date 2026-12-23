import sys
import unittest
from pathlib import Path

root = Path(__file__).resolve().parents[2]
sys.path.insert(0,str(root/'scripts'))
from research_chains import Chains


class ChainTests(unittest.TestCase):
    def setUp(self):
        def recipe(output, inputs, key):
            return dict(id=key, outputItem=output, outputQuantity=2, fullStaffTicks=3, requiredStaff=2,
                        energyPerBatchMinor=4, inputs=[dict(quantity=q,itemId=i) for i,q in inputs])
        recipes = [recipe('bar',[('raw',2)],'melt'),recipe('part',[('bar',2),('raw',1)],'assemble'),
                   recipe('bar',[('raw',4)],'other')]
        rules = dict(industry=dict(city=dict(consumer=dict(basket=[]),enterpriseTax=5),partsBuy=90,plantUse=0,
                                  packaging=False), workshops=dict(cyclePercent=100),cityDemand=dict(periodTicks=100),
                     handling=dict(personalVolumePerTick=10),productionContent=dict(imports=[], modernizations=[],
                     versions=[dict(recipeId=x['id'],baseRecipe=x['id'],technologyLevel=1,version=1) for x in recipes]))
        level = dict(recipeId='melt',additionalRecipeIds=['assemble','other'],priceMinor=100,materials=[],
                     level=1,outputCapacity=100,workshopSlots=1)
        w = dict(rules=rules,resources=[dict(itemId='raw')],buildingTypes=[dict(levels=[level],footprint=[0],id='mill')],
                 plotPriceMinor=10,logistics=dict(wageMinor=1),harvestTicksPerUnit=2,personalInventoryCapacity=20,
                 items=[dict(id=k,basePriceMinor=v,unitVolume=1) for k,v in [('raw',5),('bar',25),('part',40)]],recipes=recipes)
        self.model = Chains(dict(world=w))

    def test_payroll_multi_input_and_own_transfer(self):
        m = self.model
        self.assertEqual((6,4,0,0),m.operations(m.products['part'][0]))
        x = m.source('part',2,'integrate')
        self.assertEqual(35,x.cash)
        self.assertIn('melt',x.route)
        self.assertEqual(80,m.source("part",2,"local").cash)
        self.assertTrue(all(x['gross']==x['tax']==0 for x in m.rows() if x['channel']=='reuse'))

    def test_cascade_and_alternatives(self):
        m = self.model
        m.price['raw'] += 3
        self.assertEqual(44,m.source('part',2,'integrate').cash)
        m.products['bar'][1]['inputs'][0]['quantity'] = 1
        self.assertEqual(36,m.source('part',2,'integrate').cash)

    def test_cycle_and_missing(self):
        m = self.model
        m.products['bar'].pop()
        m.products['bar'][0]['inputs'][0]['itemId'] = 'part'
        self.assertIsNone(m.source('part',2,'integrate'))
        self.assertIsNone(m.source('part',2,'capital'))
        self.assertIsNone(m.source('missing',1,'local'))

    def test_indivisible_goods_and_multiple_loads(self):
        m=self.model
        m.volume['part']=12
        self.assertEqual((48,8),m.trip(2,'part'))
        m.volume['part']=24
        self.assertIsNone(m.source('part',1,'local'))
        self.assertFalse(any(x['item']=='part' and x['channel']=='export' for x in m.rows()))
        m.world['rules']['enterpriseSupply']=dict(cartEnabled=True,cartPriceMinor=9,cartCapacity=50)
        cart=Chains(dict(world=m.world))
        self.assertEqual(9,cart.cart)
        self.assertEqual(50,cart.capacity)
        self.assertTrue(all(x['fixed']==119 for x in cart.rows()))

    def test_no_demand_no_payback(self):
        self.assertTrue(all(x['paybackFloor'] is None for x in self.model.rows()))
