# Endurance test

Runs a cluster of Elsa hosts from the Essentials image on PostgreSQL, gives it a mix of realistic work, and breaks something
several times a minute. An independent check then judges whether Elsa kept its promises. Use it before a release, and after a
change to how the engine stores, owns or repeats work.

## Run it

You need Linux with Docker, and an image. Name a published one, or
[build one from your checkout](../../docker/profiles/README.md#build-essentials-from-your-checkout). Run the test from the commit that the image was
built from, because the settings it gives the hosts belong to that image.

```bash
dotnet run -c Release --project tools/endurance -- --image elsaworkflows/elsa-essentials-host:<version> --duration 00:10:00
```

The exit code is 0 when nothing was found, 1 when something was, and 2 when the run could not be judged. Every option is a property
of [`EnduranceSettings`](EnduranceSettings.cs), which says what it does and what the default is. The ones you need most:

| Option | Meaning |
|---|---|
| `--duration 3.00:00:00` | Three days. The report is replaced every minute, so you can follow a long run. |
| `--rate 2` | Orders a second. Everything runs on one machine, so four cores carry about two with faults, and five without. A machine that can't keep up reports slow orders, which then say nothing about Elsa. |
| `--faults none` | Load only. Such a run may not repeat a single effect, unless it also upgrades the hosts. |
| `--faults "postgres hangs"` | One kind of fault, as the event log names it. Use it to find the cause of a finding. |
| `--seed 42` | The same faults, on the same machines, in the same order. The moment they hit still differs a little. |
| `--sharedDatabase true` | The engine uses the same database as the rest of Elsa, and then starts runs in another way. Test both. |
| `--upgradeTo <image>` | A rolling upgrade under load. Around the middle of the run the hosts get this image one by one, ten minutes apart, so faults also hit a cluster of two releases. The report counts the upgraded hosts among the faults. Three hosts need a run of at least an hour. |
| `--retention 00:15:00` | How long finished runs stay. Growth is only judged in a run of at least four times this. |

Ctrl+C ends the load early, and the run is still judged. Before the load has started there is nothing to judge. A second Ctrl+C ends it at once.

The output folder, `endurance-output` unless `--output` names another, must be new or empty. It holds `report.md`, `events.log` with
every fault and finding in order, `resources.csv`, and the logs of each host.

## What Elsa promises, and how that is checked

A host can die between doing something and writing down that it did. So no engine can promise that an outside effect happens
exactly once. Elsa promises this instead:

| Promise | How the test checks it |
|---|---|
| Work that Elsa accepted is done completely, whatever fails. | Every accepted order shows all its steps to the outside world. |
| Work that Elsa refused does not happen. After an unclear answer, it happens completely or not at all. | Refused orders have no effects. Orders with an unclear answer have none, or all. Only a second run of a singleton may be refused: any other refusal is a finding. |
| While the database is away, the API asks to come back later. | It answers 503. Any 500 is a finding. |
| A step that was interrupted may run again. It then has the same `Idempotency-Key`, so the receiver can recognise it. | A step may arrive several times under one key, with the same content. A second key for a step is a finding: it would be a second payment. |
| Once a step has completed, its result stays the same, and it doesn't run again. | The receiver gives each effect its own receipt. Later steps have to send back exactly those receipts. |
| A start with an idempotency key can be asked again, and there is still one run. | The caller asks again after every unclear answer. |
| An event reaches every run that was already waiting for it. | The test publishes an event once the wait is stored, and the run has to continue. |
| A parent continues once with the result of each child. | The parent sends back the receipts of its children. |
| A delay is never too short, and survives the host that started it. | The receiver measures the time between the steps. |
| A timer never starts more runs than it was due, and goes on after every fault. | The runs are counted, and the timer may not be silent for two minutes. |
| A workflow can be started on every host from the moment that it is published. Publishing or deleting one disturbs no other workflow, and no run that has started. | Workflows are published, started once and deleted during the whole load. A start of any workflow that is refused is a finding. |
| Only one run of a singleton workflow is active. | The times between the first and the last step of the runs never overlap. |
| A waiting run can be cancelled, and no later step runs once Elsa has confirmed it. | The cancellation has to be confirmed before a wait of three minutes is over. The order stays open until after the moment at which the next step would have run. |
| Nothing stays behind. | At the end the tables of the engine hold no run, overdue message, wait or job of an ended run that is still there a minute later. What stays is named. |
| A host that was down or cut off takes part again, and no host ends by itself, also when PostgreSQL is silent for a minute. | A restarted host is ready within five minutes. Every ten minutes everything is repaired, and within two minutes every host must own a share of the work. A host that can't reach PostgreSQL while it starts waits for it. |
| A host that is asked to stop ends within a minute, unless PostgreSQL hangs meanwhile. Then it is killed, and the other promises still hold. | The test measures it at every deployment. |
| The shell of a host can be reloaded while it works. | A reload succeeds within five minutes, also when PostgreSQL is away at first, and the other promises still hold. |
| A newer release can replace a host while the others still run the older one. | With `--upgradeTo`, all promises on this list hold for the mixed cluster too. |
| A host that disappears does not hold up the others. | The connections of a host without power stay open in PostgreSQL. The orders of the other hosts must still finish in time. |
| A host does not leak, and tables do not grow once runs are deleted at the same rate as they are added. | Memory, threads, files and connections of a host that lives through the whole run, and the size of every table, in the last quarter against the second quarter. Four tables keep a small row for a week after a run is deleted, so only a run of more than a week could judge them. A run with an upgrade judges the tables only, because no host lives through it. |

"Accepted" means a 2xx answer. A finding of the kind "test failed" is about the test itself: the run proves nothing, but Elsa may be
fine. The reasons behind these promises are in
[Ownership and fencing](../../docs/architecture/ownership-and-fencing.md).

## What goes wrong during a run

Each machine has faults of its own, so several things can be broken at the same time.

| Machine | Faults |
|---|---|
| Every host | Its connections to PostgreSQL break, or stay open while no byte arrives. Its shell is reloaded, as after a change of settings |
| Every host but the first | Killed, frozen for up to 40 seconds, stopped and started like a deployment, or without power: gone, and PostgreSQL is never told |
| PostgreSQL | All sessions ended, restarted, killed, or frozen for up to a minute |

No fault takes the first host down. That keeps the cluster reachable, and a leak only shows in a process that lives long.

## Find your way

- [`Scenarios`](Scenarios): one file for each kind of work, with the workflow, how it is driven and what must come out. Add one by
  deriving from `Scenario` and listing it in `EnduranceRun`.
- [`Orders`](Orders): the open orders, and the outside world that receives their effects.
- [`Cluster`](Cluster): the hosts and their settings, PostgreSQL, the network between them, and the client.
- [`Faults`](Faults): what breaks, and how it is repaired.
- [`Checks`](Checks): what is judged.
