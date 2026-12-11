# Change a process that has runs in flight

## Problem

The acceptance rules for a disability policy change on 1 July. On that day 300 applications are somewhere in the process: some wait for a doctor's report, some for an underwriter. The change touches the workflow, the reusable activity "Assess application" and the decision table "Acceptance". The intake API gets a new required field.

Four questions must have an answer before anything is published. Which rules apply to the 300 open applications? Which version of "Assess application" and of the table does each workflow use after the change? Do callers of the API that do not send the new field still get an answer? And do test, acceptance and production get the same three changes, together?

Without answers, the change reaches production in parts. The workflow is new and the table is old. A run started in June continues with half of July's rules.

## What you get without doing anything

- A run keeps the published version of the workflow it started with. Publishing changes new runs only.
- A published workflow keeps the exact version of each [reusable activity](../glossary.md#reusable-activity) it uses, the version of each [decision table](../glossary.md#decision-table) selected on its steps, and each Dispatch Workflow target picked from the list.
- Publishing a reusable activity refuses a breaking change without a new major version.
- Studio shows when a newer version of a reusable activity is available, and reviews the move before you make it.
- A saved version is a fixed snapshot. Unpublish stops new starts and leaves open runs alone.
- The persistence mode and the incident strategy are part of the published version.

Not fixed for you: an [activity](../glossary.md#activity) built in code moves to the newest installed version with the same major number. Settings, [script libraries](../glossary.md#script-library), [connections](../glossary.md#connection) and computed Dispatch Workflow targets are read while the run goes. And there is no action that moves a run in flight to a newer version of its workflow.

## Practice

**A published version fixes the workflow, its reusable activities, its decision tables and the dispatch targets picked from the list. Activities built in code move within their major version, and settings, script libraries, connections and computed dispatch targets are read while the run goes. Decide for each change whether it is compatible or breaking, choose what happens to runs in flight, and move workflow, reusable activities, decision tables and configuration through the environments as one release.**

```mermaid
flowchart TD
    A[A change is ready] --> B{May open cases finish<br/>on the old rules?}
    B -->|Yes| C[Publish. Open runs finish<br/>on their own version]
    B -->|No| D{Can the case<br/>start again?}
    D -->|Yes| E[End open runs through their<br/>business path and start new ones]
    D -->|No| F[Operations moves each case<br/>by an agreed procedure]
```

| Runs in flight | Use when | What happens |
|---|---|---|
| Let them finish | The old rules may still be applied to open cases | Publish. Open runs finish on their own version |
| End and start again | The old rules may not be applied any more, and the case can start again | Each open run ends through its business path, and a new run starts on the new version |
| Move by procedure | The case must follow the new rules and cannot start again | Operations follows an agreed, tested procedure per case. The engine does not move a run |

Which parts are fixed at publication, and which a change reaches while a run goes, is listed in full on [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## Why

- **A run must know its rules.** A run that starts on June's rules and continues on July's cannot be explained to the customer or to an auditor.
- **A breaking change in a part reaches every workflow that uses it.** Named compatible or breaking, a change can be checked before it is published, not after runs fault.
- **The parts that move while a run goes reach old runs too.** A new activity version within the same major, a setting or a script library reaches a run that started months ago. They must stay compatible.
- **Half a release is a new, untested process.** A new workflow with an old table behaves in a way nobody reviewed.

## Rules

1. **A run keeps the version it started with**: the workflow, the reusable activities inside it, the decision tables it evaluates and the dispatch targets picked from the list. Publishing changes new runs only.
2. **A caller is bound to an exact version of a reusable activity and a decision table.** A workflow gets a newer one only when it is changed and published again. An activity built in code, a computed Dispatch Workflow target, settings and script libraries do not wait for that. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).
3. **Name each change compatible or breaking.** What is breaking is listed in [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).
4. **Choose for runs in flight before publishing**: let them finish, end them and start again, or have operations move them. Write the choice in the release note.
5. **One release, one source.** The definitions and tables that belong together come from source control and reach each environment together. Configuration differs per environment and is found by name.

## In the workflow

**Before the change:**

1. List what changes: the workflow, each reusable activity, each decision table, each HTTP contract, each connection or setting.
2. Mark each change compatible or breaking, with rule 3.
3. Count the open runs and find the longest wait. Operations has this view. See [Operate and recover runs](operate-and-recover.md).
4. Choose with the process owner what happens to open runs. "Let them finish" is the default. Choose "end and start again" when the old rules may not be applied any more. Ask operations before you count on moving a run.

**Making the change:**

1. Change a decision table and publish it. It gets a new version number; the published version before it stays as it is.
2. Change a reusable activity and save it as a new version. Give a breaking change a new major version.
3. In each workflow that uses the reusable activity, select the step. Studio shows "Recommended v… available". Use **Change exact version** and read the review: the number of breaking changes, inputs that are no longer bound and outcomes that are no longer connected. Repair these. For many workflows at once, use the **Activity definition upgrades** page: it makes a plan from the bottom up and changes nothing until you apply it.
4. In each workflow that evaluates the table, check the **Decision** input of **Evaluate Decision**. An exact version stays on that version until you change it. "Latest" is resolved when the workflow is published, so publish the workflow again to take the new table.
5. Check each **Dispatch Workflow**. A target chosen from the list is fixed when the calling workflow is published: publish the caller again to start the new version. A target given by an expression starts whatever is published when the step runs, and its inputs are not checked at publication. Keep the inputs of such a workflow compatible.
6. Save and **Publish** each workflow. New runs use the new version from that moment. HTTP routes and other triggers switch at the same moment.

**For an HTTP contract:**

1. Add fields as optional. A caller that does not send them still gets a valid answer.
2. For a breaking change, publish a new route next to the old one, for example with a version in the path, and keep the old one until the callers have moved. See [Offer a process over HTTP](expose-http-api.md).

**After the change:**

1. Keep every connection, setting and system that an older version calls available until the last run of that version has ended.
2. To stop new starts without a successor, use **Unpublish**. Open runs go on. **Restore** brings the publication back.
3. To go back, publish the earlier saved version again. Runs started on the withdrawn version finish on it, so decide for those too.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Activities that stay compatible within a major version: no removed input, no changed meaning, no new outcome | Activity | Old runs fault after a deployment with an unknown activity or input |
| The old major version of an activity kept installed next to the new one while runs use it | Host setting | A run started months ago faults because its activity version is gone |
| A release pipeline that takes workflows, reusable activities and decision tables from source control and brings them to each environment in a fixed order: tables, then reusable activities, then workflows | Check in the pipeline | Workflow and decision table reach production on different days, or a definition is changed by hand in production |
| Reconciliation of workflow definitions from a folder of files or a Git repository at start-up, with publication switched on where the environment must follow the source | Host setting | Production holds what was clicked, not what was reviewed |
| The pipeline step that carries reusable activities and decision tables to the next environment and publishes them | Check in the pipeline | Version numbers differ between acceptance and production for the same content |
| Connections, settings and secrets with the same names in every environment and different values | Host setting | A definition must be edited before it can be promoted |
| A report of open runs per workflow version, by age and by step | Report | Nobody can say how many runs a change touches, or a release waits until "all running instances are finished" |
| A tested procedure per process for a case that must move to new rules and cannot start again | Agreement | Open runs are deleted or cancelled to "clean up" before a release |
| Separate rights for changing and for publishing, for workflows and for decision tables | Permission | A change is published by the person who made it, without a decision. See [Control who may start, act, see and change](control-access.md) |

## Elsa 4 capabilities used

- **Working draft and saved versions**: a saved version is an immutable snapshot with a semantic version number. The next major number is used unless the author asks for a specific higher one.
- **Publish, Unpublish, Restore**: publishing a version makes it the one new runs start on. Unpublish stops new starts and leaves open runs and the published content in place.
- **Pinned runs**: a run and its waits stay bound to the exact published content they started on. That content is kept while runs refer to it.
- **Reusable activity versions**: a published workflow stays on the activity version it was published with. A comparison classifies a change and states the smallest version increase it needs.
- **Activity versions**: a published workflow uses the newest installed version of an activity built in code with the same major number; a step faults when none is installed.
- **Change exact version** and **Activity definition upgrades**: review and apply a move to a newer activity version, per step or as a plan over many workflows.
- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)**: a target picked from the list is fixed at publication of the caller and its inputs are checked then; a computed target is resolved when the step runs.
- **Decision tables**: drafts and immutable numbered published versions. Evaluate Decision binds an exact version or the latest at publication of the workflow, and the workflow carries that content.
- **Persistence mode and incident strategy** are part of the published version.
- **Reconciliation from files or Git**: definitions are read at start-up and can be published in the same step. A file that changes content under an existing version number is not applied, so every change gets a new number.
- **Export**: "Export JSON" and "Export artifact" for a workflow; a decision table as a decision file.

## Checks

- [ ] Every change in the release is marked compatible or breaking in the release note.
- [ ] The release note says what happens to runs in flight.
- [ ] The release note names who decided what happens to runs in flight.
- [ ] Every workflow that uses a changed reusable activity is published again, or the release note says why it stays on the old version.
- [ ] Every workflow that uses a changed decision table is published again, or the release note says why it stays on the old version.
- [ ] Every workflow whose decision table changed in the release is published again.
- [ ] Every workflow started by a computed Dispatch Workflow target keeps its inputs compatible.
- [ ] No input, output or outcome is removed or renamed without a new major version.
- [ ] New fields in an HTTP request are optional, or the change has its own route.
- [ ] Every activity version, connection and setting that an older published version uses stays available while runs of that version exist.
- [ ] Definitions and decision tables in production come from source control through the pipeline.
- [ ] Connections and settings have the same names in every environment.
- [ ] No open run was deleted or cancelled for a release.
- [ ] Every version number means the same content in every environment.
