# Elsa.ActorFoundation.BuiltIn.Store.EntityFrameworkCore

Relational stores for the Built-in Actor Foundation, using Entity Framework Core for schema and cold paths.

## Run history rows

The writer that appends a journal row also writes its history rows in the same transaction: the row's range in
`FoundationSequencedJournal`, its first structural outcomes in `FoundationJournalPlayback`, the first malformed entry in
`FoundationJournalPlaybackInvalid`, and the scope memberships in `FoundationJournalPlaybackScopes`. The host classifies the
entries; the schema has no triggers. History is readable as soon as the run's commit lands. The owned commit, the typed
first turn and inline promotion are the three writers.

The database guards one range per actor and revision (a unique key), Playback and scope rows that are unique per activity,
ordinal and sequence, and the removal of every history row with its journal row (foreign keys). Gap-free ranges per actor,
a history for every journal row and the classification rules are the writer's.

The check `playback-writer-parity <sqlite|postgres>` writes an edge-case corpus through real commits and compares the stored
rows with one expected result for both engines.
