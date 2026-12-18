"""Чтение журнала и локальный перевод не требуют запущенной модели."""
import json
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/'scripts'))
from research_automation import journal, translate, world
from research_lab_presets import automation_plans


class AutomationTests(unittest.TestCase):
    def setUp(self):
        work=tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.root=Path(work.name).resolve()
        self.lab=SimpleNamespace(views=SimpleNamespace(folder=lambda key:self.root,attempt=lambda k,j,a:j))
        self.args=dict(id='series',job='a',attempt=1)
        for job in ['a','b']:
            (self.root/job).mkdir()

    def test_journal_groups_stages_redacts_and_waits_for_complete_lines(self):
        path=self.root/'a'/'model-decisions.jsonl'
        def write(stage):
            return json.dumps(dict(tick=30,actor=dict(value=2),trace=dict(decisionId='one',
                resolution=stage,requestJson=json.dumps(dict(prompt='a',requestedTick=10,trigger='investment:9')),
                responseJson='Authorization: sample',reasonCode='QueueFull')))
        path.write_text(write('Requested')+'\n'+write('FallbackResolved'),encoding='utf-8')
        self.assertEqual('Requested',journal(self.lab,self.args)['rows'][0]['status'])
        with path.open('a',encoding='utf-8') as stream:
            stream.write('\n')
        rows=journal(self.lab,dict(self.args,actor='2',category='strategy',status='errors',first=10,last=10))
        self.assertEqual(1,rows['total'])
        self.assertEqual('[скрыто]',rows['rows'][0]['response'])
        self.assertEqual(0,journal(self.lab,dict(self.args,job='b'))['total'])
        path.write_text(write('ModelResolved')+'\n',encoding='utf-8')
        self.assertEqual('ModelResolved',journal(self.lab,self.args)['rows'][0]['status'])

    def test_command_receipt_does_not_replace_request_tick(self):
        row=dict(tick=42,actor=dict(value=2),decisionId="abc",resolution="ModelResolved",
                 commands=[dict(id="buy",result=dict(status="Accepted"))])
        (self.root/'a'/'model-command-results.jsonl').write_text(json.dumps(row)+'\n')
        request=dict(tick=12,trace=dict(decisionId="abc",resolution="Requested"))
        (self.root/'a'/'model-decisions.jsonl').write_text(json.dumps(request)+'\n')
        item=journal(self.lab,dict(self.args,status='accepted',last=20))['rows'][0]
        self.assertEqual((12,42,1),(item['tick'],item['resolved'],item['coreAccepted']))
        self.assertEqual(0,journal(self.lab,dict(self.args,status='acquired'))['total'])
        row['commands'][0]['purchase']=dict(tick=97,vehicleId=14)
        (self.root/'a'/'model-command-results.jsonl').write_text(json.dumps(row)+'\n')
        request['trace'].update(reasonCode="IntentAccepted",resolution="ModelResolved")
        (self.root/'a'/'model-decisions.jsonl').write_text(json.dumps(request)+'\n')
        acquired=journal(self.lab,dict(self.args,status='acquired'))['rows'][0]
        self.assertEqual(dict(tick=97,vehicleId=14,status='Acquired'),acquired['execution'])

    def test_graphs_are_bounded_by_world_and_keep_endpoints(self):
        for key,n in [('a',200),('b',900)]:
            (self.root/key/'economy-samples.jsonl').write_text(''.join(
                json.dumps(dict(tick=i,produced=n+i))+'\n' for i in range(n)))
            rows=world(self.lab,dict(self.args,job=key))['samples']
            self.assertEqual(144,len(rows))
            self.assertEqual([0,n-1],[rows[0]['tick'],rows[-1]['tick']])
            self.assertEqual(n,rows[0]['produced'])

    def test_cache_is_local_model_specific_and_checks_numbers(self):
        data=dict(text='Freight 12',model='local',enabled=True)
        with patch('research_automation.http.client.HTTPConnection') as connect:
            response=connect.return_value.getresponse.return_value
            response.status=200
            response.read.return_value=json.dumps(dict(response='Перевозка 12')).encode()
            self.assertFalse(translate(self.root,data)['cached'])
            self.assertTrue(translate(self.root,data)['cached'])
            connect.assert_called_once_with('127.0.0.1',11434,timeout=25)
            self.assertFalse(translate(self.root,dict(data,model='second',lookup=True))['cached'])
            response.read.return_value=b'{"response":"13"}'
            with self.assertRaises(ValueError):
                translate(self.root,dict(data,refresh=True))
            response.read.return_value=b'{"response":"BuyVehicle 12 kg"}'
            for changed in ['BuyVehicle -12 kg','BuyVehicle 12 ms','AssignVehicle 12 kg']:
                with self.assertRaises(ValueError):
                    translate(self.root,dict(data,text=changed))
            self.assertTrue(translate(self.root,dict(clear=True))['cleared'])
            connect.return_value.request.side_effect=ConnectionRefusedError()
            with self.assertRaises(ValueError):
                translate(self.root,data)

    def test_templates_keep_the_two_maps_and_the_historical_control(self):
        plans,guides=automation_plans()
        self.assertEqual(6,len(plans))
        self.assertEqual(set(guides),{p['id'] for p in plans})
        self.assertEqual(plans[0]['scenario'],plans[1]['scenario'])
        self.assertEqual('real-economy-v1-7',plans[0]['economy'])
        self.assertEqual('hybrid',plans[2]['mode'])
        self.assertTrue(plans[-1]['scenario'].endswith('long-tract-v3.json'))
        self.assertEqual(2,len(plans[-1]['factors'][0]['values']))
