"""Independent, hand-declared RuntimeHistoryIdentity recipes. No production code is loaded.

Opaque identities are framed as UTF-16LE Base64; payloads remain exact JSON values.
The first stable release freezes these recipes and their complete owned DTO contracts.
"""
from pathlib import Path
import base64
import hashlib
import importlib.util
import json

spec = importlib.util.spec_from_file_location('canonical_fixture', Path(__file__).with_name('generate-variable-hash-vectors.py'))
helper = importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)


def opaque(value):
    return None if value is None else base64.b64encode(value.encode('utf-16-le', errors='surrogatepass')).decode()


def pin(value):
    canonical = helper.canonical(numbers(value))
    return canonical, hashlib.sha256(canonical.encode()).hexdigest()


def numbers(value):
    if isinstance(value, bool):
        return value
    if isinstance(value, int):
        return helper.Number(str(value))
    if isinstance(value, dict):
        return {key: numbers(item) for key, item in value.items()}
    if isinstance(value, list):
        return list(map(numbers, value))
    return value


def generate():
    vectors = []

    def add(name, family, value, **inputs):
        canonical, digest = pin(value)
        vectors.append(dict(name=name, family=family, **inputs, canonical=canonical, sha256=digest))

    for name, fields in [('simple', ['checkpoint', 'name', 'subject']), ('framing-a', ['a\0b', 'c', 'd']),
                         ('framing-b', ['a', 'b\0c', 'd']), ('surrogate-a', ['a', 'b', '\ud800']),
                         ('surrogate-b', ['a', 'b', '\ud801'])]:
        encoded = list(map(opaque, fields))
        add(name, 'id', dict(zip(['logicalCheckpointId', 'name', 'subject'], encoded)), fields=encoded)
    for name, fields in [('null', [None]), ('empty', ['']), ('order-a', ['a', 'b']), ('order-b', ['b', 'a']),
                         ('surrogate-a', ['\ud800']), ('surrogate-b', ['\ud801'])]:
        encoded = list(map(opaque, fields))
        add(name, 'binding', encoded, fields=encoded)
    return vectors


if __name__ == '__main__':
    target = Path(__file__).with_name('history-hash-vectors.json')
    target.write_text(json.dumps(generate(), ensure_ascii=True, indent=2) + '\n', encoding='utf-8')
