"""Test-only encoder comparison over pipes; never logs or saves a request."""
import hashlib
import json
import os
import sys

import libriichi
import numpy as np
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from worker import validate_visibility


def digest(state, kan):
    obs, mask = state.encode_obs(4, kan)
    if obs.shape != (1012, 34) or mask.shape != (46,):
        raise ValueError('shape')
    result = [hashlib.sha256(obs.tobytes()).hexdigest(), hashlib.sha256(mask.tobytes()).hexdigest()]
    if sys.argv[1:] == ['--test-corrupt']:
        result[0] = ('0' if result[0][0] != '0' else '1') + result[0][1:]
    return result


print('{"status":"ready"}', flush=True)
for line in sys.stdin:
    try:
        request = json.loads(line)
        validate_visibility(request)
        state = libriichi.state.PlayerState(request['seat'])
        for event in request['events']:
            state.update(json.dumps(event, separators=(',', ':')))
        if not np.array_equal(np.asarray(request['own'], dtype=np.uint8), np.frombuffer(state.tehai, dtype=np.uint8)):
            raise ValueError('hand')
        result = {'status': 'ok', 'normal': digest(state, False)}
        if any(option['primary'] == 42 for option in request['options']):
            result['kan'] = digest(state, True)
        if any(option['primary'] == 37 for option in request['options']):
            state.update(json.dumps({'type': 'reach', 'actor': request['seat']}))
            result['reach'] = digest(state, False)
        print(json.dumps(result, separators=(',', ':'), sort_keys=True), flush=True)
    except Exception:
        print('{"status":"error"}', flush=True)
