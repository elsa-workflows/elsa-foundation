---
status: accepted
date: 2026-12-23
---

# The engine uses standard EF persistence behind one storage contract

Status: accepted (23 December 2026). The direction is the owner's decision of 23 December 2026
([Decided by the owner](#decided-by-the-owner)). The owner approved the design below the same day.
Amended 24 December 2026: startup also checks the [worker indexes](#worker-indexes).
Amended 26 December 2026: the [list of raw SQL](#4-plain-ef-by-default-one-generic-batch-writer) is complete, and plain EF is no longer kept as a second way to commit.

## In short

- Every engine table is in the EF Core model and is created by normal EF migrations.
- The application applies migrations at startup, or refuses to start while any are pending. The host chooses.
- Startup also refuses a store whose worker indexes are missing or changed.
- The database holds no triggers. The rules they enforced move into C#, with tests.
- Plain EF is the default. The busiest save uses one generic writer that builds its SQL from the EF model. Any other custom SQL needs a measurement.
- The engine reaches storage through one contract without EF types, so a MongoDB provider can implement it.

## Context

The engine's durable store is `essentials/src/ActorFoundation/BuiltIn/Store/EntityFrameworkCore` (about 37,500 lines).
At `df7d4353e0` it differs from how the rest of Elsa persists data:

| Area | Rest of Elsa | Engine |
|---|---|---|
| Schema | EF model and migrations for SQLite, PostgreSQL, SQL Server and MySQL | EF knows about 10 of 53 PostgreSQL tables. Handwritten SQL creates the rest |
| Upgrades | EF migrations | Handwritten upgrades between numbered store formats: 68 defined, 2 in use |
| Startup check | Pending migrations, through `EfDatabaseMigrator` | Compares the installed catalog with an expected copy, so an index added by an operator stops the host ([#6906](https://github.com/elsa-workflows/elsa-foundation/issues/6906)) |
| Rules | C# | C#, repeated in 9 PostgreSQL and 16 SQLite triggers |
| Providers | Four relational engines | PostgreSQL and SQLite. SQL Server and MySQL refuse to start |

ADR 0099 already says that EF Core keeps the engine's schema and migrations, that ADR 0076's tooling serves them, and
that persistence is an abstraction with EF Core as one provider. The implementation moved away from that. No recorded
decision approves the separate installer.

**Timers do not depend on triggers.** The owning node polls for messages due in the next 10 seconds, keeps them in memory
and fires each at its time (`BuiltIn/Durable/Worker.cs`). This design keeps that.

## Decided by the owner

23 December 2026:

1. The engine gets normal EF migrations.
2. Startup checks pending migrations and the version marker only (amended on 24 December, see [below](#worker-indexes)). A host set to migrate does so. A host set not to
   migrate fails at startup while any migration is pending.
3. The comparison of the installed catalog with an expected copy is removed.
4. EF knows every table. EF Core is one implementation of the persistence contract; MongoDB and later providers must be possible.
5. The engine should not depend on database triggers. Provider-specific code needs a good reason.
6. Existing preview databases and their data are not preserved.
7. The design in this document is approved.
8. The engine's tables are exempt from the version column of #2119. The marker versions the whole store.
9. #6993 finishes first. Slice 4 waits for it.

24 December 2026:

10. Startup also checks that the worker indexes exist. This amends decision 2. Decision 3 stands: nothing else in the catalog is compared.

## Evidence

The [measurement report](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/ef-versus-custom-sql-2026-12-23.md) has the method, numbers and limits.

- **EF can describe every table.** One model and one migration per database create the engine's tables, columns, indexes and
  keys on PostgreSQL and SQLite. EF cannot model foreign keys that are checked only when the transaction commits, nor the view, the sequence
  and the two functions in [section 3](#3-no-triggers).
- **A few writes depend on those delayed checks.** With ordinary foreign keys, 30 of 35 PostgreSQL checks pass. The others show that
  a start receipt is written before its start, and a timed job message is removed before the record that protects it.
- **The triggers go before the delayed foreign keys.** When a parked job's result replaces its message, `kernel_preserve_parked_live_job` requires the
  protecting record first and an ordinary foreign key requires the message first. No order satisfies both.
- **The triggers are a second line of defence.** 35 of the engine's PostgreSQL checks ran with all nine triggers on and off. The
  failures came from tests that corrupt rows on purpose or inspect the triggers. SQLite and rare timing were not covered.
- **For one workflow, plain EF costs the database no more than SQL.** With one writer both use about the same database CPU. With four writers SQL used
  45 to 50% more. EF uses 0.5 to 1.2 ms more application CPU.
- **In batches of 10 or more, SQL is 3 to 7 times faster.** The engine saves in batches under load, so this matters.
- **That SQL can come from the EF model.** The benchmark's inserts were generated from it, without handwritten SQL per table.
- **The save is a small part of today's single-workflow cost.** The engine uses 2.6 to 3.8 ms of database CPU and about 50 statements; saving the same rows takes about 0.5 ms.

## Decision

### 1. One storage contract

ADR 0099 names four logical seams. They become the contract, in a project without EF Core or ADO.NET types. A provider
implements all four as one unit.

| Part | Responsibility | Replaces |
|---|---|---|
| **Ownership** | Node heartbeat, take, retake and release partitions, database time | The same methods on `IKernelStore` |
| **Commit** | Apply one batch atomically, only while the owner still holds the partition | `CommitAsync`, and 33 internal batch fields that only the EF store understands |
| **Delivery** | Accept starts, events, requests, schedule occurrences and operator commands without duplicates; return due messages | `PollAsync`, `AddAsync`, `AddEventAsync`, and the EF-only admission, event start, start protection and schedule stores |
| **Reads** | Actor lists, history, journal, retention selection | `LoadAsync`, the view reads, and the EF-only read stores |

Rules for the contract:

- It states outcomes in domain words: accepted, duplicate, refused, lost ownership. No SQL, `DbTransaction`, `DbContext`,
  lock or isolation level appears in it.
- Provider differences are not exposed as feature flags. Every supported provider passes the same contract tests.
- A published start also protects its executable in the Runtime store. When both stores share a database, they commit together
  through an opaque transaction handle that the provider supplies. Otherwise the existing two-step path runs.
- The host selects a registered provider. The closed `sqlite`/`postgresql` switch in `KernelShellStorage` goes away.

Business rules stay above the contract, in C#, once. A provider only guarantees atomicity, uniqueness, ordering and the ownership check.

For a commit, the owner of the actor decides what a turn does and tells the store with a command (`TurnCommand`). The store locks the actor's row,
checks that the row still has the revision on which the owner decided and that the messages of the turn are still the next ones due, and
writes. It compares an operator's message with the stored one too. It does not make the decision again. `ContinueActor` and every `OperatorDecision` work this way, and so does `ParkActor` for an actor that is
stored: the messages it keeps must be unchanged and not settled yet. A `SettlementCommand` leaves the actor as it is. The store checks that the messages are unchanged, and that the actor is
still in the state in which they can be settled. `TimeOutJob` puts a result in the place of a background job's ticket and
deadline, and does not read the actor's state. Only the store knows the database's time in the transaction, so it decides that the deadline has passed. `StartActor` writes a
new actor and settles the message that started it, if that message is unchanged. A `ParkActor` of a first turn does the same, and keeps the
message. `StoreInMemoryActor` writes an actor that ran in memory until now. Nothing about it is stored, so the store has no row or message to compare.

A rule that needs the database's time, an answer from the host, or another round trip stays in the store. These are the rules of a commit that stay there:

- A start in memory is recorded before the host protects its executable, and the commit takes that record away. Nothing of the start is stored when the
  host does not protect it, when the record or the owner's lease has run out in database time, or when the operation was started before.
- When an actor that ran in memory failed, the database's time says which of its messages are due. Those are kept for a recovery, and the later ones stay
  in its inbox. The message that it failed on must be due.
- A start that must be stored together with its first turn shares its transaction with the protection of its executable, and needs no record before. The
  owner's command says which turns can. The store refuses the start when the host has not configured that.
- The host protects the executables of new children before the commit.
- An ended workflow is deleted only when it has no job or child left. A child that ended gets no more messages. An ended workflow still ends its
  children page by page, and the store finds the next page.

### 2. All tables in EF, with normal migrations

- One EF model describes every engine table, key, index and check constraint. Each relational provider has a context class and
  a migrations folder, as `RuntimeDbContext` has.
- The engine registers as an EF module (`[EfModule]`) in the change that makes startup use the migrations. `dotnet elsa persistence` then handles
  it like any other module, including generating a SQL script for a deployment pipeline. Registered earlier, the command would create
  tables that the engine still installs itself.
- SQL Server and MySQL get the engine's tables before its store. Until slice 6 adds the store, a host that selects the engine there refuses
  to start.
- Startup goes through `EfDatabaseMigrator`. `AutoMigrate` applies migrations. `Validate` throws `EfPendingMigrationsException`,
  which names the module, the pending migrations and the command to run.
- The version marker has one job: stop an application from running against data of another version. `EfDatabaseMigrator` compares it
  with the version that the store's migration history leaves, before it applies or validates anything. So startup,
  `persistence apply` and `persistence validate` all refuse such a store. A newer migration that keeps the version is accepted, so two
  versions of a host can run side by side during an upgrade.
- **No version on each engine row.** [#2119](https://github.com/elsa-workflows/elsa-foundation/issues/2119) gives
  every table of an EF module a version column with its own index. The engine's tables have none: the marker versions the whole
  store. Adding the column costs an extra index write for every row in the tables the engine writes most. The engine keeps the marker
  and its tables are exempt. The guard test names that exemption.
- The running application does not need permission to create or change tables under `Validate`.
- SQLite's `STRICT` and `WITHOUT ROWID`, which EF cannot express, are dropped.

#### Worker indexes

Startup checks four indexes on `elsa_engine_worker_assignment`: `OriginSlot`, `Queued`, `ReceiptDue` and `PendingResult`. A store without
them has a complete migration history and still goes wrong. Without the unique `OriginSlot`, two workers can hold the same slot of one
workflow. Without the others, workers scan the table each time they look for work.

- A host refuses to start when one is missing or its definition differs. The message names the index. On PostgreSQL, storage options
  such as `fillfactor` may differ.
- The check runs before the first write to a new store, and again before a node takes ownership. It does not depend on whether the
  host runs workers, because every store has the table. An index that is dropped later is not guaranteed to be noticed until the next start.
- Indexes that an operator adds are ignored, so the fault in [#6906](https://github.com/elsa-workflows/elsa-foundation/issues/6906) does not return.
- Every database compares the indexes with the EF model: the columns with their order, the condition, and whether the index is unique.

### 3. No triggers

| PostgreSQL trigger | What it does | Where the rule goes |
|---|---|---|
| `kernel_require_root_checkpoint_writer` | Refuses changing or deleting a run except through a valid checkpoint | Commit validation, against the row the owner loaded |
| `kernel_require_root_journal_revision` | Refuses a journal entry that does not follow the current checkpoint | Commit validation |
| `kernel_require_root_outcome_checkpoint` | Refuses an outcome entry unless the run was saved at the same revision | Commit validation |
| `kernel_require_terminal_child_notice_settlement` | Refuses removing a child from the list before its final notice is settled | The commit deletes the notice it selected, counts the deleted rows, and rolls back when the count differs |
| `kernel_job_generation` | Refuses moving the job counter backwards | Commit validation. For a run that a tenant started, it computes the only counter allowed from the stored run and its messages. Other runs also have a condition in the update itself |
| `kernel_physical_retirement` | Refuses clearing a run that has not ended, and refuses undoing it | Commit validation, and the condition of the update itself |
| `kernel_keep_root_first_revision` | Refuses changing a run's first revision | No engine statement updates it. The property is read-only after insert in the EF model, for when the engine writes through that model |
| `kernel_preserve_parked_live_job` | Refuses changing the stored job message of a parked run. Also locks the run on insert | Commit validation. Every writer of that row takes the partition's ownership check first. An insert also locks the run's row, as the trigger does, before it checks whether the run is parked |
| `kernel_root_self_insert` | Unpacks a base64 value into a binary column on insert | Nothing. PostgreSQL keeps the base64 text, as SQLite does |

SQLite's extra triggers repeat these rules or delete settled child notices and pending outcomes. The C# writer does that work,
as it already does on PostgreSQL for notices.

PostgreSQL also has four objects that are not triggers. They go in the same slice as the triggers:

| Object | What it does | What replaces it |
|---|---|---|
| View `FoundationRootMessages` | Joins the two parts that `kernel_root_self_insert` splits a message into | Nothing. The message is no longer split |
| Function `kernel_insert_event` | Adds an event unless it exists, and picks its actor | The insert that every message uses. An event's key is computed from the event, so a second copy finds the key taken |
| Sequence `kernel_event_actor` | Numbers new event actors | An identifier made in C# |
| Function `kernel_actor_list_filter` | Turns a header into the JSON that lists filter on | The C# writer already does this in the shipped setup. The function leaves with the installer |

The base64 text takes a third more space than the binary column did. It is used only for a message with characters that a text column
cannot hold. PostgreSQL now also counts that text against the size limits, as SQLite does. A failed message of this kind larger than
about 12 MB can no longer be retried after a park.

The triggers that fill the run list and the workflow history, and `kernel_commit_window`, are installed only by old test profiles. The
shipped setup never has them. They leave with the installer.

A trigger is removed only in a change that also:

1. adds a test where the C# rule refuses the invalid write, and
2. for `kernel_preserve_parked_live_job` and `kernel_physical_retirement`, adds a test with two writers racing on a real database.

Tests that tamper with rows through raw SQL are rewritten against the C# rule or deleted. Someone who edits the database by hand can
then store an invalid row. Other Elsa tables already work that way.

### 4. Plain EF by default, one generic batch writer

The EF provider uses tracked saves, `ExecuteUpdate`, `ExecuteDelete` and LINQ. Two things are built on top of it.

**A batch writer for the engine's save.** It takes the same entities as `SaveChanges` and reads table names, columns, keys and concurrency checks from
the EF model. It sends one statement per table and kind of change, in one round trip. Adding a table or column needs no SQL. Each database supplies only how to pass a set
of rows. [Why the commit is not EF](../architecture/ownership-and-fencing.md#why-the-commit-is-not-ef) has the measurement.

**A short list of raw SQL**, for things EF cannot express:

| Operation | Reason |
|---|---|
| Locking rows, and taking free rows | EF has no row locks, and no way to skip rows that others have locked |
| Reading a job and its workflow, both locked | One statement has to hold both rows |
| Deleting expired rows | A host skips the rows that another host deletes, and stops after a number of rows |
| Heartbeat of a node | One statement inserts or updates the row with the database's clock |
| Database time for leases | Clocks differ between servers |
| Insert unless it exists: waits and event numbers | Stops duplicates without an exception for each of them |
| Holding a name that is not a row, such as an event's key | Advisory locks, or their equivalent |
| Beginning a transaction that holds the store's version | On PostgreSQL it is one round trip with the begin, which the budget of a start needs |
| Snapshot reads, and limits on waiting, statements and idle sessions | Settings of the session that each database names in its own way |
| Checking the worker indexes | It reads the catalog of the database |
| `LISTEN` and `NOTIFY` on PostgreSQL, `KILL QUERY` on MySQL | No EF equivalent |
| `FORCE INDEX` for the inbox on MySQL | After a quiet time MySQL trusts old statistics, and reads every waiting message |

The SQL that differs per database is in one class per database, `EngineDialect` and its commit part `CommitDialect`. `PostgresWakeSignal` and
`PostgresReplyRelay` have `LISTEN` and `NOTIFY`.

Adding to this list needs a measurement or a missing EF feature, named in the pull request.

### 5. Providers

PostgreSQL and SQLite move first, because they work today. SQL Server and MySQL follow through the same model and tests; they stay
a release requirement. MongoDB ships later. A small
MongoDB implementation of the commit and delivery parts runs the contract tests earlier, to prove that nothing relational leaked in.

## Order of work

Each slice leaves `main` working and has its own pull request or pull requests.

| # | Slice | Result | Overlap with other engine work |
|---|---|---|---|
| 1 | Full EF model and first migrations for PostgreSQL and SQLite, beside the current installer | A test compares the tables both routes create and lists every accepted difference | A change to an engine table also changes the model |
| 2 | Move the rules to C#. Drop the triggers, the view, the sequence and the functions | No triggers | Changes to checkpoint or parking rules |
| 3 | Reorder the writes that need delayed foreign keys. Startup uses the migrations. Remove the installer, the catalog comparison and the upgrades | Standard migration behaviour | Any change that adds a table |
| 4 | Remove unused formats, profiles and flags | One schema and one code path | High: private worker jobs ([#6993](https://github.com/elsa-workflows/elsa-foundation/issues/6993)) builds on qualification formats |
| 5 | Introduce the contract, route every bypass through it, and replace the handwritten save with EF and the batch writer | Replaceable storage | High |
| 6 | SQL Server and MySQL. MongoDB proof | Four relational providers, one contract | Low |

**What needs to pause.** Slice 1 can run beside everything. From slice 1, a pull request that adds an engine table or column adds it to the
EF model and generates a migration. Before slice 4, #6993 finishes. This design asks that no new store format is added meanwhile.

[#6906](https://github.com/elsa-workflows/elsa-foundation/issues/6906) reviews the schema before the 4.0 freeze. It should review the schema after slice 3.

## Consequences

- Operators add an index, run migrations from a pipeline and inspect the schema with standard tools.
- Preview databases are deleted and created again.
- "The kernel writes its own commit SQL" (16 November, [decision register](../architecture/decisions.md)) is replaced by section 4. The owner's
  25 November decision to keep all guard triggers, which the register never listed, is withdrawn. ADR 0099 section 5 and its rows for ADR 0073 and 0076
  are amended with this ADR.
- Slice 5 repeats the end-to-end measurement before the handwritten save is removed. The batch writer must match the current throughput at 32 callers (about 1,100 simple workflows
  per second in the report) and must not raise database CPU per workflow.
- The database no longer catches an engine bug that writes an invalid row. Commit validation and its tests carry that.
- The change is large and touches the engine's most sensitive code shortly before 4.0. Doing it after the release would mean migrating
  customers' running workflows.

## Alternatives considered

- **Keep the installer and add a read-only startup check.** This solves deployment without table permissions. It leaves a second migration system to maintain, and the owner rejected it.
- **Migrations for the schema, triggers kept through raw SQL in migrations.** Less work, but every provider needs its own copy of the rules, and MongoDB has no equivalent.
- **Plain EF for every save.** Simplest, but starts were limited to about 2,000 per second in the save-only test, against 12,600 with SQL.
- **Keep the handwritten save.** Fast, but it is written separately for PostgreSQL and SQLite, and every new column has to be added by hand.
