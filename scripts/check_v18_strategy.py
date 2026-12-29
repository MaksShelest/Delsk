"""Локальный имитатор протокола. Не измеряет интеллект модели или GPU."""
import json
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer


class FakeChat(BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def send_json(self, value):
        raw = json.dumps(value).encode()
        self.send_response(200)
        self.send_header('Content-Type','application/json')
        self.send_header('Content-Length',str(len(raw)))
        self.end_headers()
        try:
            self.wfile.write(raw)
        except (BrokenPipeError, ConnectionResetError):
            pass

    def do_GET(self):
        if self.path != '/v1/models':
            self.send_error(404)
            return
        self.send_json(dict(data=[dict(id=k) for k in ('sim-a','sim-b')]))

    def do_POST(self):
        if self.path != '/v1/chat/completions':
            self.send_error(404)
            return
        req = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
        model = req['model']
        prompt = req['messages'][-1]['content']
        if 'observationVersion' in prompt:
            view = json.loads(prompt.split('\n')[-1])
            row = {k:view[k] for k in ('decisionId','actorId','observationVersion','sessionEpoch')}
            self.server.calls.append((model,row['actorId'],row['observationVersion']))
            if model == 'slow':
                time.sleep(.65)
            elif model == self.server.delay:
                time.sleep(.35 if row['observationVersion']==1202 else .06)
            if model == 'foreign':
                row['actorId'] += 1
            targets = ('AcceptWholesale','OfferWholesale')
            pick = next((o for o in view['options'] if o['goal'] in targets),view['options'][-1])
            if model.startswith('baseline-'):
                pick=view['options'][0]
            override=self.server.choices.get((row['actorId'],row['observationVersion']))
            if override:
                pick=next(o for o in view['options'] if o['goal']==override)
            self.server.responses.append((model,row['actorId'],row['observationVersion']))
            label='Имитатор подтверждает V18' if pick['id']=='p0' else 'Имитатор выбирает альтернативу'
            answer = json.dumps(dict(row,optionId=pick['id'],reasonSummary=label))
        else:
            answer = '{"ok":true}'
        if model == 'invalid':
            answer = '{"optionId":"p0","command":"MoveTo"}'
        self.send_json(dict(model=model,choices=[dict(message=dict(role='assistant',content=answer),finish_reason='stop')],
                            usage=dict(prompt_tokens=500,completion_tokens=45),timings=dict(predicted_ms=90)))


def simulator(port=0):
    server = ThreadingHTTPServer(('127.0.0.1',port),FakeChat)
    server.calls = []
    server.responses = []
    server.choices = {}
    server.delay = None
    threading.Thread(target=server.serve_forever,daemon=True).start()
    return server


if __name__ == '__main__':
    import sys
    with simulator(int(sys.argv[1])) as api:
        print(api.server_address,flush=True)
        threading.Event().wait()
