# Plain EF versus custom SQL in the engine's store

Measured on 23 December 2026 at `df7d4353e0` for [ADR 0102](../../adr/0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md).
PostgreSQL only.

## Findings

1. **For one workflow at a time, EF costs the database no more than SQL.** With one writer the database CPU is about the same. With four writers SQL used 45 to 50% more. EF uses more application CPU: 0.8 to 1.2 ms per new workflow.
2. **In batches of 10 or more, SQL is 3 to 7 times faster** and uses 5 to 13 times less application CPU.
3. **That SQL does not have to be handwritten per table.** The SQL side of this test builds its inserts from the EF model.
4. **The shipped engine spends far more on a single workflow than the save itself costs.** It sends 48 to 53 statements and uses 2.6 to 3.8 ms of database CPU; saving the same rows takes about 0.5 ms. Under load it shares work well: about 10 statements and 0.9 ms.

## The save on its own

Both sides save the same rows to the same tables, with the ownership check, in one round trip and one transaction. Triggers were off for both.
Each value is the median of three alternating runs.

- **New**: a simple workflow that starts and finishes, 18 new rows.
- **Step**: an existing workflow moves on, 3 updated and 2 new rows.

| Save | Workflows per save | Writers | EF, workflows/s | SQL, workflows/s | EF database CPU | SQL database CPU | EF app CPU | SQL app CPU |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| New | 1 | 1 | 701 | 1,408 | 0.53 ms | 0.48 ms | 1.19 ms | 0.41 ms |
| New | 1 | 4 | 1,499 | 2,182 | 0.55 ms | 0.83 ms | 1.65 ms | 0.46 ms |
| New | 10 | 4 | 1,726 | 9,437 | 0.43 ms | 0.24 ms | 1.19 ms | 0.15 ms |
| New | 100 | 4 | 1,997 | 12,629 | 0.36 ms | 0.23 ms | 1.03 ms | 0.08 ms |
| Step | 1 | 1 | 1,329 | 2,560 | 0.19 ms | 0.24 ms | 0.80 ms | 0.26 ms |
| Step | 1 | 4 | 2,704 | 4,146 | 0.29 ms | 0.42 ms | 0.93 ms | 0.24 ms |
| Step | 10 | 4 | 7,145 | 19,516 | 0.12 ms | 0.11 ms | 0.34 ms | 0.07 ms |
| Step | 100 | 4 | 6,458 | 44,285 | 0.12 ms | 0.06 ms | 0.38 ms | 0.04 ms |

CPU is per workflow.

## The shipped engine, end to end

The repository's own measurement (`PostgreSql_workflow_database_cost_report`): a real host, workflows started over HTTP, current custom SQL and triggers.

| Workflow | Callers | Workflows/s | Statements per workflow | Database CPU per workflow |
|---|---:|---:|---:|---:|
| Simple, one save | 1 | 134 to 165 | 48 | 2.6 to 3.0 ms |
| Simple, one save | 32 | 1,104 to 1,108 | 10 | 0.9 ms |
| With a 50 ms wait | 1 | 14 | 110 | 9.6 to 10.0 ms |
| With a 50 ms wait | 32 | 261 to 266 | 52 to 54 | 6.5 to 6.8 ms |

These are the last two of three runs. During the first, other work kept the machine busy and the results at 32 callers were unusable (28 simple workflows/s).
Its single-caller simple run gave 3.8 ms and 53 statements.

The database CPU here also covers accepting the start, looking up the published workflow, polling and background work. It is not
directly comparable with the table above. It shows that the choice of save method is not the main cost.

## Triggers and delayed foreign keys

Two trials on the engine's own PostgreSQL checks (35 selected checks, PostgreSQL 17):

- **Triggers off.** The checks ran with all nine triggers on and with all nine off. Off, 29 of 35 passed. The failures were in tests that corrupt rows on purpose or inspect the triggers.
- **Ordinary foreign keys.** The four foreign keys that wait for the commit were made to check at once. 30 of 35 passed. The others wrote a row before the row it refers to, or removed a row before the row that refers to it.

SQLite and rare timing were not covered.

## What this does not show

- EF inside the real engine. The engine's own "EF" setting still runs handwritten SQL for each workflow, so it could not be used for this comparison.
- SQLite, SQL Server or MySQL.
- Network delay. The database ran on the same machine, in memory. Both sides use one round trip, so delay should affect them equally.
- An isolated machine. Other work was running, and one run of each single-writer pair was visibly slower. The large differences are consistent across all runs; differences below about 30% are not reliable.
- Removing messages. Neither side deleted the message that woke the workflow.

## Method

PostgreSQL 17 in a container limited to four CPUs, with its data in memory. .NET 10, Npgsql EF Core provider 10.0.0. The EF model was generated from
an installed engine database. Rows were copies of a real run's rows with new keys. Each run used a fresh copy of the database, warmed up first, and
checked the saved row count afterwards. Database CPU is the container's own counter.

Two mistakes were found and fixed before the final runs: a completion check that polled the database heavily, and copied rows that shared
one navigation collection, which made EF about four times slower than it is.
