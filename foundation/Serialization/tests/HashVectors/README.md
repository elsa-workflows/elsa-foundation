# JSON hash vectors

Expected hashes for everything Elsa stores under a JSON hash. The .NET and Studio tests compare the product's hashes with these files.

Each `generate-*.py` computes its `*-hash-vectors.json` without product code, from the canonical form in `canonical_json.py`. To change a hash on purpose, change the generator, run it with Python 3 and [explain the change](../../../../docs/serialization.md#changing-what-is-stored):

```sh
python3 foundation/Serialization/tests/HashVectors/generate-owner-hash-vectors.py
```

`json-hash-vectors.json` (the canonical form itself) and `workflow-library-binding-hash-vectors.json` have no generator and are edited by hand.
