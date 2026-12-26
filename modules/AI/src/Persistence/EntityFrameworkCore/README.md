# Assistant EF session record store

`Elsa.AI.Persistence.EntityFrameworkCore` is the opt-in durable backing for assistant sessions
([#3441](https://github.com/elsa-workflows/elsa-foundation/issues/3441),
[spec 1189](../../../../../specs/1189-weaver-recovery/spec.md)). It implements the Preview
`IAssistantSessionRecordStore` and replaces the audit sink, reader and ownership together. The default
session owner is not replaced: it writes through this store and hydrates from it, so session policy,
autonomy and durable recovery stay supported. Replacing a lifecycle service (session, streaming, invoker or
proposal) or `IAssistantTurnStateStore` while this store is selected fails shell activation
(`AssistantDurableRecoveryValidator`), because such a composition cannot recover what it records. The package carries EF Core and Relational APIs; the
host supplies its selected engine. Enable shell feature `AssistantEntityFrameworkCore` (it
depends on `Assistant` and `Secrets`), or register directly:

```csharp
services.AddAssistantEntityFrameworkCore(new()
{
    Provider = "Sqlite",
    ConnectionString = "Data Source=assistant.db"
});
```

SQLite, SQL Server, Npgsql PostgreSQL and Oracle MySQL have separate context/migration sets under
`Migrations/AI/<Provider>/`. The module uses the shared EF startup policy, named connections,
schema selection and pooling. The stable history module is `ElsaAI`.

## Selection

The store and the audit trio are chosen through `SelectAssistantSessionRecordStore` and
`SelectAssistantAuditStore` (`Elsa.AI.AssistantPersistenceSelection`). A selection replaces
only the process-local default, whichever of the two registrations runs first. A second selection,
or a selection over a store registered some other way, throws at registration; the
`AssistantRegistrationValidator` still refuses two record stores or two of any audit facet at shell
activation.

An application can instead call `modelBuilder.AddAssistantModel(Database.ProviderName!)` in its own
`DbContext`, then `services.AddAssistantStores<ApplicationDbContext>()`. Its host owns migrations.
Every operation resolves a fresh scoped context and commits independently; it never flushes pending
application changes or enlists in an application transaction.

## Tables

| Table | Holds |
| --- | --- |
| `elsa_ai_sessions` | Owner columns (actor, tenant, workspace), list columns (title, status, update and expiry time), policy revision, `ContinuedFrom`, the reached session limit, owner token, fence, lease and version; the protected session, paused turn and the audit records a recovery settlement still owes |
| `elsa_ai_messages` | One protected `AssistantMessageRecord` per message, with role, status and status reason |
| `elsa_ai_disclosure_snapshots` | Each distinct snapshot once per session: digest, size and the protected canonical text |
| `elsa_ai_context` | Each context attachment once per session, protected, keyed by the SHA-256 of its identity |
| `elsa_ai_proposals` | One protected `AssistantProposalRecord` per proposal, with status, prepared deadline and its record version |
| `elsa_ai_call_keys` | The call, invocation, turn-mutation and call-input keys, keyed by SHA-256 of the key |
| `elsa_ai_audit`, `elsa_ai_audit_owners` | Protected audit records and the first-wins owner association that scopes audit queries |
| `elsa_ai_audit_sequence` | One counter row that allocates audit append positions |

Messages, snapshots, context, proposals and keys keep their first-insertion order. Owner and identity
columns compare and order ordinally on every provider. Owner and workspace filters are exact: SQL Server's
`Latin1_General_100_BIN2` compares with PAD SPACE (and `LEN` ignores trailing spaces), so those filters also
compare each side with a fixed suffix appended, and an actor, tenant or workspace with a trailing space is a
different one.

An audit append bumps the counter row with a locking update inside its transaction and takes the new value
as its position, so concurrent appends across the deployment (for example, many sessions recovering after a
restart) wait on that row instead of colliding on the next position. The order stays distinct and gap-free,
because a rolled-back append rolls its position back too.

## Ownership, fence and lease

Every write first moves the session row's version under the writer's owner token and fence. That
conditional update takes the aggregate's row lock until commit, so competing writers of one session wait
for each other instead of racing, and the key and proposal checks that follow cannot change before the
write commits. Ownership acquisition takes the same lock before it decides. A transient provider conflict
or a racing insert of the same proposal identity by another session retries the whole operation through
the shared bounded `EfWriteRetry`. A stale owner or fence returns `OwnershipLost`,
a key recorded with another value `KeyConflict`, a proposal of another session `AlreadyExists`, and a
proposal record that moved since its writer read it `VersionConflict`; none changes anything. The same
write extends the lease, or re-acquires a lapsed lease nobody took over. Acquisition takes ownership
when the owner is this process, the lease has lapsed or was released; a takeover increments the fence,
and another process's live lease answers `OwnedElsewhere` with its expiry. Lease time is database
time (each provider's own UTC clock), so hosts share one clock. The lease is 30 seconds by default
(`LeaseSeconds`, 15 to 86400), longer than the owner's 10-second renewal.

`FindOwnerAsync` and the owner list read only plain columns; nothing is decoded before authorization.
The owner list filters actor and tenant, then workspace, then orders by update time and session id
for its cursor before the limit.

## Protection and unreadable state

Every payload column holds ciphertext from the selected `ISecretValueProtector`, bound to its purpose,
session and row identity, so ciphertext moved to another row does not authenticate. Retain the Secrets
keys across restarts. Snapshot text is returned byte-identical, so recorded digests and fingerprints
re-verify after any number of restarts. Credentials, provider SDK objects and cancellation sources are
never part of a record; the store records only the owner's Core records.

A row whose ciphertext does not authenticate, whose JSON does not decode, whose plain columns disagree
with its protected record, or whose schema version this build does not read makes hydration fail with
`AssistantSessionUnavailableException` (`assistant.session.unavailable_state`, reason `unreadable`, the cause
kept as the inner exception); nothing is settled or changed. A provider failure leaves the store as an
`AssistantContributionException` naming the session and operation, with the original exception inside.

## Tests

`modules/AI/tests/Persistence/Tests` covers the store on SQLite with the actual migrations,
including the assistant restart, deduplication, execution and ownership scenarios run over this store.
`modules/AI/tests/Persistence/ProviderTests` applies the migrations on PostgreSQL 16, SQL Server
2022 and MySQL 8.4 through Testcontainers and exercises round-trips, fencing and competing writers. It
skips without Docker unless `ELSA_REQUIRE_NATIVE_PROVIDER_MATRIX=1`.

See [extension points](EXTENSION_POINTS.md). Regenerate the pre-GA Initial migrations with
`bash tools/ef/generate-module-migrations.sh 'The assistant.*DbContext'`; temporarily remove the generated
migration API entries while their types are absent, then restore the API baseline and build normally.
