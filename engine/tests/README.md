# Engine checks

Checks of the workflow engine: which node owns a run, the durable runs themselves, and the stores they are kept in.
Most of them are command-line programs, because they simulate, stress or break the engine on purpose. The
[Engine workflow](../../.github/workflows/engine.yml) runs a fast selection on a pull request that changes the engine,
and the rest every night.

| Folder | What it checks |
|---|---|
| `Tests` | One class of the engine at a time, as xUnit tests: `dotnet test engine/tests/Tests` |
| `Simulation` | The whole engine in one process, with faults, crashes and takeovers chosen from a seed |
| `Partitions/Checks` | Which node owns a run: ownership, heartbeats, the watchdog and a stress test |
| `Persistence/Conformance` | The rules every store must follow, as cases and a stress test |
| `Persistence/InMemory.Checks` | Those rules on the in-memory store |
| `Persistence/EntityFrameworkCore/Conformance` | Those rules on PostgreSQL, SQL Server, MySQL and SQLite, and locking, deadlocks and lost connections between several sessions |
| `Model/Checks` | Workflows, HTTP, jobs and schedules on the shipped hosts |

The command-line runners stay here and combine workflow cases with the shared
[actor simulator](../../foundation/Actors/tests/Simulation),
[store conformance cases](../../foundation/Actors/tests/Persistence/Conformance) and
[relational fixtures](../../foundation/Actors/tests/Persistence/EntityFrameworkCore).
Run the [actor runtime unit tests](../../foundation/Actors/tests/Tests) with `dotnet test foundation/Actors/tests/Tests`.

## Run one

```bash
dotnet run -c Release --project engine/tests/Persistence/InMemory.Checks -- semantic
dotnet run -c Release --project engine/tests/Persistence/EntityFrameworkCore/Conformance -- postgresql "$CONNECTION" semantic
```

Use a disposable database server: the checks drop and create databases. The list of `Model/Checks` commands is in
[engine-checks.json](../../tools/ci/workflow-engine/engine-checks.json), and
`python3 tools/ci/engine_checks.py verify` fails when a command runs nowhere.

## Counter without workflow dependencies

Build the [counter fixture](../../foundation/Actors/tests/Counter/CounterActor.cs) by itself with
`dotnet build foundation/Actors/tests/Counter -c Release -p:RestoreLockedMode=true`.
Its only reference is `Elsa.Actors.Core`. The architecture tests check the project references and
the restored Release and Debug graphs.

Run `dotnet run -c Release --project engine/tests/Simulation -- --contract-actors` to exercise the counter
before the workflow model cases. The in-memory driver retries an input, replaces the owner with a timer
pending and checks both firing and cancellation. The simulator depends on the fixture. The fixture has
no dependency on the simulator.

## The simulation

One action happens at a time, chosen from the seed: a node takes or releases a partition, a turn runs, an answer from the
store is lost, a process crashes, a clock jumps, an outsider sends, suspends or cancels. Invariants are checked along the
way, and once the faults stop everything must settle. A seed fixes every choice, so a failure replays exactly:

```bash
SIM="dotnet engine/tests/Simulation/bin/Release/net10.0/Elsa.Workflows.Engine.Simulation.dll"
$SIM --seeds 20000                       # the engine alone
$SIM --native --seeds 20000              # with workflows in the mix
$SIM --seed 22 --flaw TrialPerPartition  # replay one seed with one rule switched off; prints a shortened trace
$SIM --mutations --seeds 20000           # switch off every rule in turn: each must be caught
```

Two mutations, `FenceWithoutPosition` and `DeleteWithoutCount`, are caught only together with the rule that covers them.
[mutation_gate.py](../../tools/ci/mutation_gate.py) allows exactly those.

## Before and after a refactor

A change that claims to keep behavior gives the same output for these, apart from times:

```bash
$SIM --seeds 200000 --digests before.txt
$SIM --native --seeds 20000 --actions 1000 --digests before-native.txt
$SIM --mutations --seeds 20000
$SIM --native-mutations --seeds 20000
```

The first two print a digest, and that is what must stay the same. The counts beside it cannot tell two engines apart:
a seed that breaks no invariant always counts the same actions. A seed's digest covers every act and its outcome,
every store call a worker sent and its answer, every turn and the messages it took, every reply sent to a caller, and
at the end what each caller got and the store's rows.

`--digests` writes one line per seed, so `diff before.txt after.txt` names the seeds that differ. For one of them,
`--seed N --trace file` writes the lines behind its digest, and a `diff` of two traces shows the first call that
differs. `--digest-check` shows that the digest sees a change which no invariant catches.

The digest does not cover what the simulation does not run: real threads, real databases and the shipped job path.

Run the store conformance on the affected databases as well.

The design notes, measurements and experiments that led to the engine are at the commit
[28911f13c6](https://github.com/elsa-workflows/elsa-foundation/tree/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model).
