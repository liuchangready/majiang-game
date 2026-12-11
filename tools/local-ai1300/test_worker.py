"""Standalone worker protocol checks; no request data is written to disk."""
import json
import copy
import os
from pathlib import Path
import subprocess
import sys
import tempfile


def main():
    model = os.environ['LOCAL_AI1300_MODEL']
    worker = Path(__file__).with_name('worker.py')
    env = dict(os.environ, PYTHONDONTWRITEBYTECODE='1')
    with tempfile.TemporaryDirectory(prefix='local-ai1300-test-') as directory:
        bad_env = dict(env, LOCAL_AI1300_EXPECT_ENCODER_SHA256='0' * 64)
        rejected = subprocess.Popen(
            [sys.executable, '-B', str(worker), model], cwd=directory, env=bad_env,
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            text=True, encoding='utf-8')
        try:
            assert json.loads(rejected.stdout.readline()) == {'status': 'startup_error', 'reason': 'encoder_identity'}
            assert rejected.wait(timeout=10) == 2
            assert rejected.stderr.read() == ''
        finally:
            if rejected.poll() is None:
                rejected.kill()
                rejected.wait(timeout=10)
        process = subprocess.Popen(
            [sys.executable, '-B', str(worker), model], cwd=directory, env=env,
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            text=True, encoding='utf-8')
        try:
            ready = json.loads(process.stdout.readline())
            expected_encoder = os.environ.get('LOCAL_AI1300_EXPECT_ENCODER_SHA256', '3267cc2fc76b4b6adec3b3802905f17656b73bcec5e9717df182ee76b0eac076')
            assert ready == {'status': 'ready', 'model_sha256': '9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0', 'encoder_sha256': expected_encoder, 'python_bits': 64}
            hand = ['1m', '2m', '3m', '4m', '5m', '6m', '7m', '8m', '9m', '1p', '2p', '3p', 'E']
            own = [1] * 9 + [1, 1, 1] + [0] * 15 + [1, 1] + [0] * 5
            request = {
                'seat': 0,
                'events': [
                    {'type': 'start_kyoku', 'bakaze': 'E', 'dora_marker': 'C', 'kyoku': 1,
                     'honba': 0, 'kyotaku': 0, 'oya': 0, 'scores': [25000] * 4,
                     'tehais': [hand, ['?'] * 13, ['?'] * 13, ['?'] * 13]},
                    {'type': 'tsumo', 'actor': 0, 'pai': 'S'}],
                'own': own, 'red': [False, False, False],
                'options': [{'primary': i, 'secondary': -1, 'index': i} for i, n in enumerate(own) if n]}

            def request_once(value):
                process.stdin.write(json.dumps(value, separators=(',', ':')) + '\n')
                process.stdin.flush()
                return json.loads(process.stdout.readline())

            first = request_once(request)
            assert first['status'] == 'ok' and first['inferred'] and first['inference_calls'] >= 1 and first['index'] in [x['index'] for x in request['options']], first
            forced = dict(request, options=[{'primary': -1, 'secondary': -1, 'index': 7}])
            assert request_once(forced) == {'status': 'ok', 'index': 7, 'inferred': False, 'inference_calls': 0}
            bad = dict(request, own=[0] * 34)
            assert request_once(bad) == {'status': 'error', 'reason': 'hand_mismatch'}
            leaked_hand = copy.deepcopy(request)
            leaked_hand['events'][0]['tehais'][1][0] = '9p'
            assert request_once(leaked_hand) == {'status': 'error', 'reason': 'event_visibility'}
            leaked_draw = copy.deepcopy(request)
            leaked_draw['events'].append({'type': 'tsumo', 'actor': 1, 'pai': '9p'})
            assert request_once(leaked_draw) == {'status': 'error', 'reason': 'event_visibility'}
            injected = dict(request, wall=['9p'])
            assert request_once(injected) == {'status': 'error', 'reason': 'request_shape'}
            invalid = dict(request, options=[{'primary': 99, 'secondary': -1, 'index': 0}])
            assert request_once(invalid) == {'status': 'error', 'reason': 'candidate_mapping'}
            again = request_once(request)
            assert again == first
            assert process.poll() is None
            assert not list(Path(directory).iterdir()), 'request or runtime data reached disk'
            process.stdin.close()
            assert process.wait(timeout=10) == 0
            assert process.stderr.read() == ''
        finally:
            if process.poll() is None:
                process.kill()
                process.wait(timeout=10)
    print('worker: ready, two actual inferences, hand mismatch, invalid candidate, session reuse, no request files: PASS')


if __name__ == '__main__':
    main()
