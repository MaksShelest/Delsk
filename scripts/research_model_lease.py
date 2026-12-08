"""Держит разделяемый дескриптор Delsk между заданиями одного профиля."""
from queue import Empty, Queue
import subprocess
from threading import Thread
import json


class SeriesLease:
    def __init__(self):
        self.process = None
        self.series = None
        self.log = None

    def switch(self, series, folder, job, command):
        if self.series == series:
            return self.process is not None
        self.close()
        self.series = series
        if job.get('mode') != 'hybrid' or 'hiring' in job:
            return False
        config = folder/'inputs/model.json'
        data = json.loads(config.read_text(encoding='utf-8-sig'))
        providers = [data.get('openAi'), data.get('ollama'), *(data.get('bindings') or {}).values()]
        if not any((provider or {}).get('lifecycle', {}).get('unloadOnExit') for provider in providers):
            return False
        logs = folder/'checks'
        logs.mkdir(exist_ok=True)
        self.log = logs/'model-series-lifecycle.log'
        with self.log.open('ab') as log:
            self.process = subprocess.Popen([*command[:2], '--hold-model-series', job.get('modelProvider', 'ollama'), str(config)],
                                            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=log)
        ready = Queue()
        stdout = self.process.stdout
        Thread(target=lambda: ready.put(stdout.readline()), daemon=True).start()
        try:
            if ready.get(timeout=8).strip() == b'ModelSeriesReady':
                return True
        except Empty:
            pass
        self.close()
        raise ValueError('Не удалось получить право использования модели для серии')

    def close(self):
        process = self.process
        self.process = None
        self.series = None
        if process is None:
            return
        process.stdin.close()
        try:
            process.wait(timeout=45)
        except subprocess.TimeoutExpired:
            process.kill()  # Это дочерний держатель дескриптора Delsk, а не модельный сервер.
            process.wait(timeout=3)
        with self.log.open('ab') as log:
            log.write(process.stdout.read())
        process.stdout.close()
