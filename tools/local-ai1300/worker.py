"""Local Lite inference worker. Only seat-filtered requests may be sent here.

The process owns exactly one ONNX session. Requests and exception messages are
never logged or written to disk. Each response is a single JSON line.
"""
import hashlib
import importlib.util
import json
import os
import struct
import sys

EXPECTED_SHA256 = '9f97e0ef68346ffa147ed3f6b6fa22675e4a503d5f6c1c5d6e4b66630ffe41b0'
EXPECTED_ENCODER_SHA256 = '3267cc2fc76b4b6adec3b3802905f17656b73bcec5e9717df182ee76b0eac076'


class InputError(Exception):
    pass


TILES = {str(rank) + suit for suit in 'mps' for rank in range(1, 10)} | {
    '5mr', '5pr', '5sr', 'E', 'S', 'W', 'N', 'P', 'F', 'C'
}
EVENT_FIELDS = {
    'start_kyoku': {'type', 'bakaze', 'dora_marker', 'kyoku', 'honba', 'kyotaku', 'oya', 'scores', 'tehais'},
    'tsumo': {'type', 'actor', 'pai'},
    'dahai': {'type', 'actor', 'pai', 'tsumogiri'},
    'reach': {'type', 'actor'}, 'reach_accepted': {'type', 'actor'},
    'chi': {'type', 'actor', 'target', 'pai', 'consumed'},
    'pon': {'type', 'actor', 'target', 'pai', 'consumed'},
    'daiminkan': {'type', 'actor', 'target', 'pai', 'consumed'},
    'ankan': {'type', 'actor', 'consumed'},
    'kakan': {'type', 'actor', 'pai', 'consumed'},
    'dora': {'type', 'dora_marker'},
}


def validate_visibility(request):
    if not isinstance(request, dict) or set(request) != {'seat', 'events', 'options', 'own', 'red'}:
        raise InputError('request_shape')
    seat = request['seat']
    events = request['events']
    if type(seat) is not int or seat not in range(4) or not isinstance(events, list) or not events or len(events) > 500:
        raise InputError('request_shape')
    if not isinstance(events[0], dict) or events[0].get('type') != 'start_kyoku':
        raise InputError('event_shape')
    for ordinal, event in enumerate(events):
        if not isinstance(event, dict):
            raise InputError('event_shape')
        kind = event.get('type')
        if kind not in EVENT_FIELDS or set(event) != EVENT_FIELDS[kind] or (kind == 'start_kyoku' and ordinal != 0):
            raise InputError('event_shape')
        for key in ('actor', 'target', 'oya'):
            if key in event and (type(event[key]) is not int or event[key] not in range(4)):
                raise InputError('event_shape')
        if 'tsumogiri' in event and type(event['tsumogiri']) is not bool:
            raise InputError('event_shape')
        for key in ('pai', 'dora_marker'):
            if key in event:
                hidden_draw = kind == 'tsumo' and key == 'pai' and event['actor'] != seat
                if (hidden_draw and event[key] != '?') or (not hidden_draw and event[key] not in TILES):
                    raise InputError('event_visibility')
        if 'consumed' in event and (not isinstance(event['consumed'], list) or
                                    len(event['consumed']) not in (2, 3, 4) or
                                    any(tile not in TILES for tile in event['consumed'])):
            raise InputError('event_shape')
        if kind == 'start_kyoku':
            hands = event['tehais']
            if not isinstance(hands, list) or len(hands) != 4:
                raise InputError('event_shape')
            for actor, hand in enumerate(hands):
                if not isinstance(hand, list) or len(hand) != 13:
                    raise InputError('event_shape')
                if actor == seat:
                    if any(tile not in TILES for tile in hand):
                        raise InputError('event_visibility')
                elif any(tile != '?' for tile in hand):
                    raise InputError('event_visibility')
            if event['bakaze'] not in ('E', 'S', 'W', 'N') or type(event['kyoku']) is not int or event['kyoku'] not in range(1, 5):
                raise InputError('event_shape')
            if any(type(event[key]) is not int or event[key] < 0 or event[key] > 1000 for key in ('honba', 'kyotaku')):
                raise InputError('event_shape')
            if not isinstance(event['scores'], list) or len(event['scores']) != 4 or any(type(x) is not int or abs(x) > 1000000 for x in event['scores']):
                raise InputError('event_shape')
    options = request['options']
    if not isinstance(options, list) or not 1 <= len(options) <= 200:
        raise InputError('request_shape')
    for option in options:
        if not isinstance(option, dict) or set(option) not in ({'primary', 'secondary', 'index'}, {'primary', 'secondary', 'index', 'preferred'}):
            raise InputError('candidate_mapping')
        if any(type(value) is not int for value in option.values()):
            raise InputError('candidate_mapping')
    if not isinstance(request['own'], list) or len(request['own']) != 34 or any(type(x) is not int or x < 0 or x > 4 for x in request['own']):
        raise InputError('request_shape')
    if not isinstance(request['red'], list) or len(request['red']) != 3 or any(type(x) is not bool for x in request['red']):
        raise InputError('request_shape')


def load_model(path):
    digest = hashlib.sha256()
    with open(path, 'rb') as source:
        for block in iter(lambda: source.read(1024 * 1024), b''):
            digest.update(block)
    if digest.hexdigest() != EXPECTED_SHA256:
        raise InputError('model_identity')
    options = ort.SessionOptions()
    options.intra_op_num_threads = 1
    options.inter_op_num_threads = 1
    session = ort.InferenceSession(path, sess_options=options, providers=['CPUExecutionProvider'])
    if [(x.name, x.type) for x in session.get_inputs()] != [
        ('obs', 'tensor(float)'), ('mask', 'tensor(bool)')
    ] or [(x.name, x.type) for x in session.get_outputs()] != [('q', 'tensor(float)')]:
        raise InputError('model_contract')
    return session


def score(session, state, slots, kan=False):
    obs, native = state.encode_obs(4, kan)
    if obs.shape != (1012, 34) or native.shape != (46,) or not np.isfinite(obs).all():
        raise InputError('encoder_shape')
    mask = np.zeros(46, dtype=np.bool_)
    if not slots or any(not isinstance(x, int) or x < 0 or x >= 46 for x in slots):
        raise InputError('candidate_mapping')
    mask[list(slots)] = True
    common = native & mask
    if not common.any():
        raise InputError('no_common_action')
    q = session.run(['q'], {'obs': obs[None, ...], 'mask': common[None, ...]})[0]
    if q.shape != (1, 46) or not np.isfinite(q[0, common]).all() or not np.isneginf(q[0, ~common]).all():
        raise InputError('model_output')
    return int(np.argmax(q[0]))


def predict(session, request):
    validate_visibility(request)
    seat = request['seat']
    events = request['events']
    options = request['options']
    if type(seat) is not int or seat not in range(4) or not isinstance(events, list) or not isinstance(options, list) or not options:
        raise InputError('request_shape')
    state = libriichi.state.PlayerState(seat)
    for event in events:
        state.update(json.dumps(event, separators=(',', ':')))
    own = np.asarray(request['own'], dtype=np.uint8)
    if own.shape != (34,) or not np.array_equal(own, np.frombuffer(state.tehai, dtype=np.uint8)):
        raise InputError('hand_mismatch')
    if list(state.akas_in_hand) != request['red']:
        raise InputError('hand_mismatch')
    indices = [option['index'] for option in options]
    if any(type(index) is not int or index < 0 for index in indices) or len(set(indices)) != len(indices):
        raise InputError('candidate_mapping')
    primary = {option['primary'] for option in options}
    if primary == {-1}:
        return indices[0], 0
    if -1 in primary:
        raise InputError('candidate_mapping')
    _, native = state.encode_obs(4, False)
    # The last discard can offer only pass while libriichi has no active window.
    if not native.any() and events and events[-1].get('type') == 'dahai' and sum(e.get('type') == 'tsumo' for e in events) == 70:
        if all(option['primary'] in (38, 39, 40, 41, 42, 45) for option in options):
            passes = [option['index'] for option in options if option['primary'] == 45]
            if len(passes) == 1:
                return passes[0], 0
    chosen = score(session, state, primary)
    calls = 1
    choices = [option for option in options if option['primary'] == chosen]
    if chosen == 37:
        state.update(json.dumps({'type': 'reach', 'actor': seat}))
        discard = score(session, state, {option['secondary'] for option in choices})
        calls += 1
        choices = [option for option in choices if option['secondary'] == discard]
    if chosen == 42 and len({option['secondary'] for option in choices}) > 1:
        tile = score(session, state, {option['secondary'] for option in choices}, kan=True)
        calls += 1
        choices = [option for option in choices if option['secondary'] == tile]
    if not choices:
        raise InputError('candidate_mapping')
    return choices[0]['index'], calls


def main():
    if len(sys.argv) != 2:
        return 2
    try:
        global libriichi, np, ort
        spec = importlib.util.find_spec('libriichi')
        expected_encoder = os.environ.get('LOCAL_AI1300_EXPECT_ENCODER_SHA256', EXPECTED_ENCODER_SHA256)
        if spec is None or not spec.origin or len(expected_encoder) != 64:
            raise InputError('encoder_identity')
        with open(spec.origin, 'rb') as encoder_file:
            encoder_sha256 = hashlib.file_digest(encoder_file, 'sha256').hexdigest()
        if encoder_sha256 != expected_encoder:
            raise InputError('encoder_identity')
        import libriichi
        import numpy as np
        import onnxruntime as ort
        session = load_model(sys.argv[1])
    except InputError as error:
        print(json.dumps({'status': 'startup_error', 'reason': str(error)}), flush=True)
        return 2
    except Exception:
        print('{"status":"startup_error","reason":"runtime_unavailable"}', flush=True)
        return 2
    print(json.dumps({'status': 'ready', 'model_sha256': EXPECTED_SHA256, 'encoder_sha256': encoder_sha256,
                      'python_bits': struct.calcsize('P') * 8}), flush=True)
    for line in sys.stdin:
        try:
            if len(line) > 1024 * 1024:
                raise InputError('request_size')
            index, calls = predict(session, json.loads(line))
            answer = {'status': 'ok', 'index': index, 'inferred': calls > 0, 'inference_calls': calls}
        except InputError as error:
            answer = {'status': 'error', 'reason': str(error)}
        except Exception:
            answer = {'status': 'error', 'reason': 'invalid_or_unsupported_input'}
        print(json.dumps(answer, separators=(',', ':')), flush=True)
    return 0


if __name__ == '__main__':
    sys.exit(main())
