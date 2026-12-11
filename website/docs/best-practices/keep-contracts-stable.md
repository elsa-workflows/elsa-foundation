# Keep the contracts a workflow depends on stable

## Problem

A claims process has run without trouble for a year. One morning every new claim fails at "Check coverage". Nobody changed the workflow. The night before, a script library was released with a helper function that now returns a date as text, and a step reads it as a date.

A workflow depends on many parts it does not own: activities, reusable activities, decision tables, other workflows, settings, script libraries, connections, events and other systems. When a workflow reaches into a part, for example by reading another workflow's variables or by relying on a field that is not part of a result, every change behind that part can break it. When nobody knows which parts a published workflow takes along and which it reads while it runs, every release is a gamble.

## What you get without doing anything

Elsa 4 fixes these parts when a workflow is published:

- the workflow itself: a run keeps the version it started with;
- each reusable activity, at the exact version the workflow was published with;
- each decision table, at the version selected on the step;
- each Dispatch Workflow target that is picked from the list.

Activities built in code are fixed by their major version: a published workflow uses the newest installed version with the same major number. Publishing a reusable activity refuses a breaking change without a new major version.

These parts are read while the workflow runs, and are not fixed:

- settings and other host functions, at the next step that reads them;
- script libraries, from the next start of the host;
- connections and secrets, when the step that uses them runs;
- a Dispatch Workflow target that is computed: the version published at that moment;
- event names and the content of events;
- other systems.

## Practice

**Every part a workflow uses has a contract: its name, inputs, outputs and outcomes. Use the contract and nothing behind it. Change a contract only with a new major version, and treat a change to a part that is read while workflows run as a release.**

For example, in an insurance company:

```mermaid
flowchart LR
    W[Workflow] -->|name, inputs| A[Get policy 1.x]
    A -->|result, outcomes| W
    W -->|inputs| R[Assess claim 2.0.0]
    R -->|outputs, outcomes| W
    W -->|named setting| S[(claims.paymentTermDays)]
```

| Part | Fixed at publication | A change reaches a published workflow | A breaking change needs |
|---|---|---|---|
| Reusable activity | Exact version | Only when the workflow is changed and published again | A new major version |
| Decision table | Selected version | Only when the workflow is changed and published again | A new version, and a check of every workflow that uses it |
| Activity built in code | Major version | The next time the step runs, for a compatible version | A new major version, installed next to the old one |
| Dispatch target picked from the list | Yes | Only when the caller is published again | A new major version of the target |
| Dispatch target computed at run time | No | The next time the step runs | Every caller checked by hand |
| Setting, host function | No | The next time a step reads it | A new name, with the old one kept while it is used |
| Script library | No | The next start of the host | A new function name, with the old one kept while it is used |
| Connection, secret | No | The next call | A new connection name |
| Event and its content | No | The next event | A new event name |
| Another system | No | At once | An agreement with its owner, see [Start work in another domain and learn the result](hand-off-between-domains.md) |

## Why

- **Fixed parts cannot break a published workflow.** That is why most of a workflow should depend on fixed parts.
- **Parts read while a workflow runs reach every running workflow at once.** A change to them is a release for every workflow that uses them, not only for the one you are working on.
- **A contract is what both sides agreed to.** A workflow that reads another workflow's variables, a field that is not in a result, or the order of items in a list nobody promised, breaks on a change that the owner had every right to make.
- **A major version is the signal.** Everything within a major version may be replaced without asking. A new major version says: callers must look before they move.

## Rules

1. **Use only what a contract declares.** Read the declared outputs and outcomes of a step. Do not read the variables of a reusable activity or of another workflow, and do not depend on fields a result does not declare.
2. **Prefer fixed parts.** Pick a dispatch target from the list rather than computing it, unless the workflow must choose among variants at run time. See [Vary behaviour per product or party](vary-per-product.md).
3. **A breaking change gets a new major version.** For reusable activities and activities built in code: a removed or renamed input, output or outcome, an optional input made required, a changed type or default, a new outcome, or a changed meaning is breaking. Adding an optional input or output is compatible.
4. **Keep the old major available while it is used.** A run started months ago still calls the version it was published with. Remove an old version only when no published workflow and no open run uses it. See [Change a process that has runs in flight](change-a-running-process.md).
5. **Never change the meaning of a name in place.** A setting, a script function, a connection or an event that must mean something else gets a new name. The old name stays until nothing uses it.
6. **Release parts that are read while workflows run as a release.** A change to a setting, a script library, a connection or an event goes through the same review and the same environments as a workflow, with the list of workflows that use it.
7. **Agree contracts with other systems.** The fields, answers and versions a workflow relies on are written down with the owner of the other system.

## In the workflow

1. Before you use a part, open its contract: the inputs, outputs and outcomes shown on the step, or the published description of a setting, a function or an event. Use only those.
2. Bind later steps to declared outputs. Do not copy whole results into variables to read parts of them later.
3. Pick dispatch targets from the list. If you compute one, say why in the step's description, and list the possible targets in the workflow's description.
4. When Studio shows "Recommended v… available" on a reusable activity, use **Change exact version** and read the review before you publish.
5. When you need a change to a part you do not own, ask its owner for a new version. Do not work around it in your workflow.
6. In the workflow's description, list the settings, script libraries, connections and events it uses, so that their owners can find it.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Activities whose contract stays compatible within a major version | Activity | A deployment of an activity breaks workflows that were not changed |
| The old major version of an activity kept installed while workflows and runs use it | Host setting | A run started months ago faults because its activity version is gone |
| A list of which published workflows use which setting, script function, connection and event | Report | Nobody can say what a change to a setting or a library will reach |
| Named settings, read through a host function, instead of values typed into steps | Setting | A value that may change is typed into several workflows |
| A review of changes to settings, script libraries, connections and events in the delivery pipeline | Check in the pipeline | A change to a shared part reaches production without review |
| Agreed contracts with other systems: fields, answers, versions | Agreement | A change in another system breaks a workflow without warning |

## Elsa 4 capabilities used

- **Workflow versions**: a run keeps the version it started with.
- **Reusable activity versions**: a published workflow keeps the exact version it was published with. Publishing checks that a breaking change has a new major version.
- **Activity versions**: an activity built in code has a version. A published workflow uses the newest installed version with the same major number, and a step faults when none is installed.
- **Decision table versions**: the selected version is pinned when the workflow is published.
- **Dispatch target pinning**: a target picked from the list is checked and pinned when the caller is published.
- **Change exact version and Activity definition upgrades**: review and apply a move to a newer version, per step or over many workflows.

## Checks

- [ ] No step reads a variable of a reusable activity or of another workflow.
- [ ] No step reads a field that the result of the step before it does not declare.
- [ ] Every Dispatch Workflow target is picked from the list, or the step's description says why it is computed.
- [ ] No reusable activity changed an input, output or outcome without a new major version.
- [ ] The workflow's description lists the settings, script libraries, connections and events it uses.
- [ ] No setting, script function, connection or event that the workflow uses has changed its meaning under the same name.
