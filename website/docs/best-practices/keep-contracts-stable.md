# Keep the contracts a workflow depends on stable

## Problem

A claims workflow has run without trouble for a year. One morning, each new claim fails at "Check coverage". Nobody changed the workflow. The night before, the platform team released a script library. A helper function in it now returns a date as text, and a step reads that value as a date.

A workflow depends on many parts that it does not own. Examples are activities, reusable activities, decision tables, other workflows, settings, script libraries, connections, events and other systems. Sometimes a workflow uses the inside of a part. For example, it reads the variables of another workflow, or it uses a field that is not part of a result. Then each change behind that part can break the workflow. If nobody knows which parts a published workflow takes along and which parts it reads during the run, each release is a gamble.

## What Elsa 4 does for you

When you publish a workflow, Elsa 4 fixes these parts:

- the workflow itself: a run keeps the version that it started with;
- each reusable activity, at the exact version that the workflow was published with;
- each decision table, at the version selected on the step;
- each workflow that a **Dispatch Workflow** step picks from the list, at the version published at that moment.

The host fixes an activity built in code by its major version: a published workflow uses the newest installed version with the same major number. The host refuses to publish a breaking change to a reusable activity without a new major version.

The host reads these parts during the run, and does not fix them:

- settings and other host functions, at the next step that reads them;
- script libraries, when the shell starts again, for example at a restart of the host;
- connections and secrets, when the step that uses them runs;
- a computed Dispatch Workflow target: the version that is published at that moment;
- event names and the content of events;
- other systems.

## Practice

**Each part that a workflow uses has a contract: its name, inputs, outputs and outcomes. Use the contract and nothing behind it. Change a contract only with a new major version. If the host reads a part during runs, treat a change to that part as a release.**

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
| Reusable activity | Exact version | Only when you change the workflow and publish it again | A new major version |
| Decision table | Selected version | Only when you change the workflow and publish it again | A new version, and a check of each workflow that uses it |
| Activity built in code | Major version | The next time the step runs, for a compatible version | A new major version, installed next to the old one |
| Dispatch target picked from the list | Yes | Only when you publish the caller again | A new major version of the target |
| Dispatch target computed at run time | No | The next time the step runs | A check of each caller by hand |
| Setting, host function | No | The next time a step reads it | A new name. Keep the old name while a workflow uses it |
| Script library | No | The next start of the shell | A new function name. Keep the old name while a workflow uses it |
| Connection, secret | No | The next call | A new connection name |
| Event and its content | No | The next event | A new event name |
| Another system | No | Immediately | An agreement with its owner, see [Start work in another domain and learn the result](hand-off-between-domains.md) |

## Why

- **Fixed parts cannot break a published workflow.** So most of a workflow must depend on fixed parts.
- **A change to a part that the host reads during runs reaches all running workflows immediately, or for a script library when the shell starts again.** That change is a release for each workflow that uses the part, not only for the workflow that you change.
- **A contract is what the two sides agreed.** Some workflows read the variables of another workflow, a field that is not in a result, or an order of items that nobody promised. The owner can make such a change, and it breaks these workflows.
- **A major version is the signal.** Within a major version, the owner can replace anything without asking. A new major version tells callers to look before they move.

## Rules

1. **Use only what a contract declares.** Read the declared outputs and outcomes of a step. Do not read the variables of a reusable activity or of another workflow. Do not depend on fields that a result does not declare.
2. **Prefer fixed parts.** Pick a dispatch target from the list. Compute it only if the workflow must choose among variants at run time. See [Vary behaviour per product or party](vary-per-product.md).
3. **A breaking change gets a new major version.** This applies to reusable activities and activities built in code. These changes are breaking:
   - a removed or renamed input, output or outcome;
   - an optional input that becomes mandatory;
   - a changed type or default;
   - a new outcome;
   - a changed meaning.

   A new optional input or output is compatible.
4. **Keep the old major version available while something uses it.** A run that started months ago still calls the major version that it was published with. Remove an old version only when no published workflow and no open run uses it. See [Change a process that has runs in flight](change-a-running-process.md).
5. **Never change the meaning of a name in place.** If a setting, a script function, a connection or an event must mean something different, give it a new name. The old name stays until nothing uses it.
6. **Release the parts that the host reads during runs as a release.** A change to a setting, a script library, a connection or an event goes through the same review and the same environments as a workflow. The change comes with the list of workflows that use the part.
7. **Agree contracts with other systems.** Write down, with the owner of the other system, the fields, answers and versions that a workflow depends on.

## In the workflow

1. Before you use a part, open its contract. For a step, that is its inputs, outputs and outcomes. For a setting, a function or an event, that is its published description. Use only those.
2. Bind later steps to declared outputs. Do not copy full results into variables to read parts of them later.
3. Pick dispatch targets from the list. If you compute a target, write the reason in the description of the step. List the possible targets in the description of the workflow.
4. Studio can show "Recommended v… available" on a reusable activity. If it does, use **Change exact version**. Read the review before you publish.
5. If you need a change to a part that you do not own, ask its owner for a new version. Do not go around the part in your workflow.
6. In the description of the workflow, list the settings, script libraries, connections and events that it uses. Then their owners can find the workflow.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Activities whose contract stays compatible within a major version | Activity | A new release of an activity breaks workflows that nobody changed |
| The old major version of an activity, installed while workflows and runs use it | Host setting | A run that started months ago faults because its activity version is not there |
| A list of the published workflows that use each setting, script function, connection and event | Report | Nobody knows what a change to a setting or a library will reach |
| Named settings that steps read through a host function, instead of values typed into steps | Setting | A person types a value that can change into many workflows |
| A review of changes to settings, script libraries, connections and events in the delivery pipeline | Check in the pipeline | A change to a shared part reaches production without a review |
| Agreed contracts with other systems: fields, answers, versions | Agreement | A change in another system breaks a workflow without a warning |

## Elsa 4 capabilities used

- **Workflow versions**: a run keeps the version that it started with.
- **Reusable activity versions**: a published workflow keeps the exact version that it was published with. Publication refuses a breaking change without a new major version.
- **Activity versions**: an activity built in code has a version. A published workflow uses the newest installed version with the same major number. If no compatible version is installed, the host refuses the workflow when it publishes or serves it.
- **Decision table versions**: publication of the workflow pins the selected version.
- **Dispatch target pinning**: publication of the caller checks and pins a target picked from the list.
- **Change exact version and Activity definition upgrades**: review and apply a move to a newer version, for one step or over many workflows.

## Checks

- [ ] No step reads a variable of a reusable activity or of another workflow.
- [ ] No step reads a field that the result of the step before it does not declare.
- [ ] Each Dispatch Workflow step takes its target from the list, or the description of the step says why it computes the target.
- [ ] No reusable activity changed an input, output or outcome without a new major version.
- [ ] The description of the workflow lists the settings, script libraries, connections and events that it uses.
- [ ] No setting, script function, connection or event that the workflow uses has changed its meaning under the same name.
