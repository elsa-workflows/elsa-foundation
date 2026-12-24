# Elsa.ActorFoundation.BuiltIn.Store.EntityFrameworkCore

Relational stores for the Built-in Actor Foundation, using Entity Framework Core for schema and cold paths.

## Run history rows

On the Root profiles of PostgreSQL and SQLite, the writer that appends a qualified journal row also writes its history
rows in the same transaction: the row's range in `FoundationSequencedJournal`, its first structural outcomes in
`FoundationJournalPlayback`, the first malformed entry in `FoundationJournalPlaybackInvalid`, and, on profiles with
descendant reads, the scope memberships in `FoundationJournalPlaybackScopes`. The host classifies the entries; no trigger
parses JSON. History is readable as soon as the run's commit lands. The owned commit, the typed first turn and inline
promotion are the three writers, and the stamp's journal codec (2 with Playback, 1 with the sequenced journal only) names
this layout. A store installed before it is refused; recreate it.

What the database still guards: journal revisions follow the actor's checkpoint (a trigger on `Journal`), one range per
actor and revision (a unique key), every history row cascades from its raw journal row (foreign keys; PostgreSQL
readiness checks the whole chain on profiles with descendant reads), and Playback and scope rows are unique per activity,
ordinal and sequence. Gap-free ranges per actor, a history for every qualified row, and the classification rules are the
writer's; the audit below checks them.

### History audit

`EfStore.AuditRootHistoryAsync` re-derives the history of every journal row in a window of positions with the SQL the
projection triggers ran, which reads the raw entries and stored observations independently of the host classifier, and
returns each row whose stored range, Playback rows, invalid mark or scope rows differ, including a qualified row with no
history. It reads one snapshot in a read-only transaction (a deferred one on SQLite) and writes nothing. The native runner exposes it:

```bash
dotnet Kernel.Native.Run.dll history-audit postgres "Host=…;Database=…" 0 100000
dotnet Kernel.Native.Run.dll history-audit sqlite ./elsa.db
```

It prints one `differs <part> partition <n> position <n> actor <id>` line per difference and exits 1 when any exists.
The check `playback-writer-parity <sqlite|postgres>` writes an edge-case corpus through real commits and requires the
audit to find no difference and to find each deliberate one.
