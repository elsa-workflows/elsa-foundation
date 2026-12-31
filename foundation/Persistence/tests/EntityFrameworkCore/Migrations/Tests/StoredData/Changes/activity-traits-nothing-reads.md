## What changes and why

The descriptor of an activity loses `effectFree` and `waitsOnTimerOnly`. They once decided whether a run could start before it was
recorded, and nothing reads them any more. The hash of an activity version
covers its descriptor, so all of these hashes change.

- `activity-contract-surface.baseline.json`: the hash of every activity.
- `compiler-hash-inputs.json` and `compiler-hash-vectors.json`: the descriptor in the examples lost both members.
- `declared-input-contract.json`, `dependency-set.json`, `javascript-expression.json`, `legacy-null-compatibility.json`,
  `literal-input.json`, `nested-child-slots.json`, `sequence-with-container-variables.json`: the same, and the hashes that
  follow from it.

## What happens to stored data

The hash of every activity version is different, so a host refuses the database of an earlier preview when it holds an activity
whose version stayed the same. Such a database has to be created again, as releases before 4.0 may require. Activities with
their own `[Version]` got a new patch, and an author of other activities with a fixed version does the same to keep a database.
No table or column changes.
