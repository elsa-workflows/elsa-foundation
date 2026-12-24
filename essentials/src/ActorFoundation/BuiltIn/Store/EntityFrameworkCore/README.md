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
a history for every journal row and the classification rules are the writer's; the audit below checks them.

### History audit

`EfStore.AuditRootHistoryAsync` re-derives the history of every journal row in a window of positions with its own SQL,
which reads the raw entries and stored observations independently of the host classifier, and
returns each row whose stored range, Playback rows, invalid mark or scope rows differ, including a qualified row with no
history. It reads one snapshot in a read-only transaction (a deferred one on SQLite) and writes nothing. The native runner exposes it:

```bash
dotnet Kernel.Native.Run.dll history-audit postgres "Host=…;Database=…" 0 100000
dotnet Kernel.Native.Run.dll history-audit sqlite ./elsa.db
```

It prints one `differs <part> partition <n> position <n> actor <id>` line per difference and exits 1 when any exists.
The check `playback-writer-parity <sqlite|postgres>` writes an edge-case corpus through real commits and requires the
audit to find no difference and to find each deliberate one.
