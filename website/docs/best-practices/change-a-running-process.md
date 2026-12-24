# Change a process that has runs in flight

## Problem

The acceptance rules for a disability policy change on 1 July. On that day, 300 applications are somewhere in the process. Some wait for a report from a doctor, and some wait for an underwriter. The change touches the workflow, the reusable activity "Assess application" and the decision table "Acceptance". The intake API gets a new mandatory field.

Four questions must have an answer before anybody publishes anything:

- Which rules apply to the 300 open applications?
- After the change, which version of "Assess application" and of the table does each workflow use?
- Do callers of the API that do not send the new field still get an answer?
- Do test, acceptance and production get the same three changes, at the same time?

Without answers, the change reaches production in parts. The workflow is new and the table is old. A run that started in June continues with half of the rules of July.

## What Elsa 4 does for you

- A run keeps the published version of the workflow that it started with. Publication changes only new runs.
- A published workflow keeps the exact version of each [reusable activity](../glossary.md#reusable-activity) that it uses. It also keeps the version of each [decision table](../glossary.md#decision-table) selected on its steps.
- The host refuses to publish a breaking change to a reusable activity without a new major version.
- Studio shows when a newer version of a reusable activity is available. Studio also shows a review of the move before you make it.
- A saved version is a fixed snapshot. Unpublish stops new starts and does not change open runs.
- The persistence mode and the incident strategy are part of the published version.

Elsa does not fix these parts for you:

- An [activity](../glossary.md#activity) built in code moves to the newest installed version with the same major number.
- The host reads settings, [connections](../glossary.md#connection) and computed Dispatch Workflow targets during the run. It reads [script libraries](../glossary.md#script-library) when the shell starts, and a run in flight then uses the new version.
- No action moves a run in flight to a newer version of its workflow.

## Practice

**A published version fixes the workflow, its reusable activities, its decision tables and the dispatch targets picked from the list. Activities built in code move within their major version. The host reads settings, script libraries, connections and computed dispatch targets during the run. For each change, decide if it is compatible or breaking. Choose what happens to runs in flight. Move the workflow, the reusable activities, the decision tables and the configuration through the environments as one release.**

```mermaid
flowchart TD
    A[A change is ready] --> B{May open cases finish<br/>on the old rules?}
    B -->|Yes| C[Publish. Open runs finish<br/>on their own version]
    B -->|No| D{Can the case<br/>start again?}
    D -->|Yes| E[End open runs through their<br/>business path and start new ones]
    D -->|No| F[The operator moves each case<br/>by an agreed procedure]
```

| Runs in flight | Use when | What happens |
|---|---|---|
| Let them finish | The open cases may still follow the old rules | Publish. Open runs finish on their own version |
| End and start again | Open cases must not follow the old rules any more, and the case can start again | Each open run ends through its business path. A new run starts on the new version |
| Move by procedure | The case must follow the new rules and cannot start again | The operator follows an agreed, tested procedure for each case. The host does not move a run |

[Keep the contracts a workflow depends on stable](keep-contracts-stable.md) lists all parts that are fixed at publication. It also lists the parts that a change reaches during a run.

## Why

- **A run must know its rules.** A run can start on the rules of June and continue on the rules of July. Then nobody can explain it to the customer or to an auditor.
- **A breaking change in a part reaches each workflow that uses it.** If you name each change compatible or breaking, you can check it before you publish it. You do not learn it when runs fault.
- **The parts that move during a run reach old runs too.** A new activity version within the same major version, a setting or a script library reaches a run that started months ago. These parts must stay compatible.
- **Half a release is a new, untested workflow.** A new workflow with an old table behaves in a way that nobody reviewed.

## Rules

1. **A run keeps the version that it started with.** This includes the workflow, the reusable activities in it, the decision tables that it evaluates and the dispatch targets picked from the list. Publication changes only new runs.
2. **A caller is bound to an exact version of a reusable activity and a decision table.** A workflow gets a newer version only when you change it and publish it again. An activity built in code, a computed Dispatch Workflow target, settings and script libraries do not wait for that. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).
3. **Name each change compatible or breaking.** [Keep the contracts a workflow depends on stable](keep-contracts-stable.md) lists the breaking changes.
4. **Before you publish, choose what happens to runs in flight.** Let them finish, end them and start again, or let the operator move them. Write the choice in the release note.
5. **One release, one source.** The definitions and tables that belong together come from source control. They reach each environment together. The configuration is different in each environment, and the host finds it by name.

## In the workflow

**Before the change:**

1. List what changes: the workflow, each reusable activity, each decision table, each HTTP contract, each connection or setting.
2. Use rule 3 to mark each change compatible or breaking.
3. Count the open runs and find the longest wait. The operator has this view. See [Operate and recover runs](operate-and-recover.md).
4. With the process owner, choose what happens to open runs. "Let them finish" is the default.
5. If open cases must not follow the old rules any more, choose "end and start again".
6. Before you plan to move a run, ask the operator.

**Making the change:**

1. Change a decision table and publish it. It gets a new version number. The published version before it stays as it is.
2. Change a reusable activity and save it as a new version. Give a breaking change a new major version.
3. In each workflow that uses the reusable activity, select the step. Studio shows "Recommended v… available".
4. Use **Change exact version**. Read the review. The review shows the number of breaking changes. It also shows the inputs that are no longer bound and the outcomes that are no longer connected. Repair these.
5. For many workflows at the same time, use the **Activity definition upgrades** page. It makes a plan from the bottom up. It changes nothing until you apply it.
6. In each workflow that evaluates the table, check the **Decision** input of **Evaluate Decision**. An exact version stays on that version until you change it. For "Latest", the host picks the version when you publish the workflow. So publish the workflow again to get the new table.
7. Check each **Dispatch Workflow**. If you chose a target from the list, it is fixed when you publish the caller. Publish the caller again to start the new version.
8. A target from an expression starts the version that is published when the step runs. The host does not check its inputs at publication. Keep the inputs of such a workflow compatible.
9. Save and **Publish** each workflow. From that moment, new runs use the new version. HTTP routes and other triggers change at the same moment.

**For an HTTP contract:**

1. Add fields as optional. A caller that does not send them still gets a valid answer.
2. For a breaking change, publish a new route next to the old route. For example, put a version in the path. Keep the old route until the callers have moved. See [Offer a process over HTTP](expose-http-api.md).

**After the change:**

1. An older version can still have runs. Until its last run ends, keep available each connection, setting and system that it calls.
2. To stop new starts without a successor, use **Unpublish**. Open runs continue. **Restore** brings the publication back.
3. To go back, publish the earlier saved version again. Runs that started on the withdrawn version finish on it. Decide for those runs too.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Activities that stay compatible within a major version: no removed input, no changed meaning, no new outcome | Activity | After a new release, old runs fault with an unknown activity or input |
| The old major version of an activity, installed next to the new one while runs use it | Host setting | A run that started months ago faults because its activity version is not there |
| A release pipeline that takes workflows, reusable activities and decision tables from source control to each environment in a fixed order: tables, reusable activities, workflows | Check in the pipeline | A workflow and its decision table reach production on different days. Or a person changes a definition by hand in production |
| Reconciliation of workflow definitions from a folder of files or a Git repository at start-up, with publication on where the environment must follow the source | Host setting | Production holds what somebody clicked, not what somebody reviewed |
| The pipeline step that takes reusable activities and decision tables to the next environment and publishes them | Check in the pipeline | For the same content, version numbers are different in acceptance and production |
| Connections, settings and secrets with the same names in each environment and different values | Host setting | A person must edit a definition before it can go to the next environment |
| A report of open runs for each workflow version, by age and by step | Report | Nobody knows how many runs a change touches. Or a release waits until "all open runs are finished" |
| A tested procedure for each process, for a case that must move to new rules and cannot start again | Agreement | Before a release, a person deletes or cancels open runs to "clean up" |
| Separate rights to change and to publish, for workflows and for decision tables | Permission | The person who made a change publishes it without a decision. See [Control who may start, act, see and change](control-access.md) |

## Elsa 4 capabilities used

- **Working draft and saved versions**: a saved version is a fixed snapshot with a semantic version number. It gets the next major number, unless the workflow engineer gives an exact version above the latest.
- **Publish, Unpublish, Restore**: new runs start on the published version. Unpublish stops new starts. It keeps open runs and the published content.
- **Pinned runs**: a run and its waits stay bound to the exact published content that they started on. The host keeps that content while runs use it.
- **Reusable activity versions**: a published workflow stays on the activity version that it was published with. A comparison classifies a change and gives the smallest version increase that it needs.
- **Activity versions**: a published workflow uses the newest installed version of an activity built in code with the same major number. If no compatible version is installed, the host refuses the workflow when it publishes or serves it.
- **Change exact version** and **Activity definition upgrades**: review and apply a newer activity version for one step, or as a plan for many workflows.
- **[Dispatch Workflow](../reference/activities/runtime/dispatch-workflow.md)**: publication of the caller checks the inputs of a target picked from the list. The host finds a computed target when the step runs.
- **Dispatch target pinning**: a caller keeps the version of a target picked from the list that was published with the caller, until you publish the caller again. *Not yet run by the default host.*
- **Decision tables**: drafts become fixed, numbered published versions. Evaluate Decision binds an exact version, or the latest version at publication of the workflow. The workflow carries that content.
- **Evaluate Decision on every start**: the step runs in a run that an HTTP Endpoint, an Event, a schedule, a standalone trigger or **Dispatch Workflow** starts. *Not yet run by the default host.*
- **Persistence mode and incident strategy**: part of the published version.
- **Reconciliation from files or Git**: the host reads definitions at start-up and can publish them in the same step. It does not apply a file that changes content under an existing version number. So each change gets a new number.
- **Export**: "Export JSON" and "Export artifact" for a workflow, and a decision file for a decision table.

## Checks

- [ ] The release note marks each change in the release as compatible or breaking.
- [ ] The release note says what happens to runs in flight.
- [ ] The release note names who decided what happens to runs in flight.
- [ ] Each workflow that uses a changed reusable activity is published again, or the release note says why it stays on the old version.
- [ ] Each workflow that uses a changed decision table is published again, or the release note says why it stays on the old version.
- [ ] Each workflow whose decision table changed in the release is published again.
- [ ] Each workflow that a computed Dispatch Workflow target starts keeps its inputs compatible.
- [ ] Nobody removed or renamed an input, output or outcome without a new major version.
- [ ] New fields in an HTTP request are optional, or the change has its own route.
- [ ] Each activity version, connection and setting that an older published version uses stays available while runs of that version exist.
- [ ] Definitions and decision tables in production come from source control through the pipeline.
- [ ] Connections and settings have the same names in each environment.
- [ ] Nobody deleted or cancelled an open run for a release.
- [ ] Each version number means the same content in each environment.
