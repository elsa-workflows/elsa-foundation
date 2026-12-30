## What changes and why

The hash of an activity version covers its contract and no longer its labels, help texts, editors and options, so that a
host starts when only those changed ([ADR 0107](../../../../../../../../docs/adr/0107-an-activity-version-fixes-its-contract-not-its-wording.md)).
The descriptor of a C# activity, which a compiled workflow copies, holds the contract only, and its version has no build
metadata.

- `compiler-hash-vectors.json`: the descriptor in the examples lost its labels.
- `declared-input-contract.json`, `dependency-set.json`, `javascript-expression.json`, `legacy-null-compatibility.json`,
  `literal-input.json`, `nested-child-slots.json`, `sequence-with-container-variables.json`: the same, and the hashes that
  follow from it.

## What happens to stored data

The hash of every stored activity version is different, so a host refuses a database of an earlier preview. Such a
database has to be created again, as releases before 4.0 may require. No table or column changes.
