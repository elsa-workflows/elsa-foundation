# Elsa.ActorFoundation.BuiltIn.Store.EntityFrameworkCore

Relational stores for the Built-in Actor Foundation, using Entity Framework Core for schema and cold paths.

## Run history rows

The writer that appends a journal row numbers its entries (`FirstSequence` to `LastSequence`) and writes its history rows in
the same transaction: its first structural outcomes in `elsa_engine_playback_activity`, the first malformed entry in
`elsa_engine_playback_gap`, and the scope memberships in `elsa_engine_playback_scope`. The host classifies the
entries; the schema has no triggers. History is readable as soon as the run's commit lands. The owned commit, the typed
first turn and inline promotion are the three writers.

A scope row says that an activity is inside a composite activity, at any depth. The composite activity itself has no row: it
is always the first of its scope. The scope `''` lists the activities whose path to the root is unknown.

The database guards Playback and scope rows that are unique per activity, ordinal and sequence. Gap-free numbers per actor, a
history for every journal row, the classification rules, and the removal of every history row with its run are the writer's.

The check `playback-writer-parity <sqlite|postgres>` writes an edge-case corpus through real commits and compares the stored
rows with one expected result for both engines.
