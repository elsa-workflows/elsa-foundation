# JSON hash vectors

Expected hashes for everything Elsa stores under a JSON hash. The .NET and Studio tests compare the product's hashes with these files.

Each `generate-*.py` computes its `*-hash-vectors.json` without product code, from the canonical form in `generate-variable-hash-vectors.py`. To change a hash on purpose, change the generator and run it with Python 3:

```sh
python3 essentials/tests/Serialization/HashVectors/generate-owner-hash-vectors.py
```

`json-hash-vectors.json` (the canonical form itself) and `workflow-library-binding-hash-vectors.json` have no generator and are edited by hand.

Changing `json-hash-vectors.json` also changes `goldenSignature` in [the Studio register](../../../../studio/scripts/baselines/json-hash-review.json); `pnpm check:json-hashes` in `studio` says so.
