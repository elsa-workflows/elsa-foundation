---
id: change-a-running-process
title: Change a process that has runs in flight
principles: [diagram-is-the-procedure, configuration-is-named]
capabilities: [workflow-versions, publish-unpublish-restore, pinned-versions, reusable-activity-versions, upgrade-plans, dispatch-target-pinning, decision-table-versions, definition-reconciliation, export]
evidence: none
---

# Change a process that has runs in flight

## Problem

The acceptance rules for a disability policy change on 1 July. On that day 300 applications are somewhere in the process: some wait for a doctor's report, some for an underwriter. The change touches the workflow, the reusable activity "Assess application" and the decision table "Acceptance". The intake API gets a new required field.

Four questions must have an answer before anything is published. Which rules apply to the 300 open applications? Which version of "Assess application" and of the table does each workflow use after the change? Do callers of the API that do not send the new field still get an answer? And do test, acceptance and production get the same three changes, together?

Without answers, the change reaches production in parts. The workflow is new and the table is old. A run started in June continues with half of July's rules.

## Practice

**Every published version is fixed, and so is everything it uses. Decide for each change whether it is compatible or breaking, choose what happens to runs in flight, and move workflow, reusable activities, decision tables and configuration through the environments as one release.**

```mermaid
flowchart TD
    A[A change is ready] --> B{May open cases finish<br/>on the old rules?}
    B -->|Yes| C[Publish. Open runs finish<br/>on their own version]
    B -->|No| D{Can the case<br/>start again?}
    D -->|Yes| E[End open runs through their<br/>business path and start new ones]
    D -->|No| F[Operations moves each case<br/>by an agreed procedure]
```

Five rules follow:

1. **A run keeps the version it started with**: the workflow, the reusable activities inside it and the decision tables it evaluates. Publishing changes new runs only.
2. **A caller is bound to an exact version.** A workflow gets a newer reusable activity or decision table only when it is changed and published again. Nothing follows "the newest" by itself, except a Dispatch Workflow whose target is computed.
3. **Name each change compatible or breaking.** Removing or renaming an input, output or outcome, making an optional input required, changing a type or a default, and adding an outcome are breaking. Adding an optional input or output is compatible.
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
2. For a breaking change, publish a new route next to the old one, for example with a version in the path, and keep the old one until the callers have moved. See [Expose an HTTP API](expose-http-api.md).

**After the change:**

1. Keep every connection, setting and system that an older version calls available until the last run of that version has ended.
2. To stop new starts without a successor, use **Unpublish**. Open runs go on. **Restore** brings the publication back.
3. To go back, publish the earlier saved version again. Runs started on the withdrawn version finish on it, so decide for those too.

## Provided by the .NET engineer

| What | Why |
|---|---|
| Activities that stay compatible within a major version: no removed input, no changed meaning, no new outcome | So older published workflows and their open runs keep working after a deployment |
| A new version of an activity next to the old one for a breaking change, with the old one kept installed while runs use it | A run started months ago still calls the old one |
| A release pipeline that takes workflows, reusable activities and decision tables from source control and brings them to each environment in a fixed order: tables, then reusable activities, then workflows | So no environment gets half a change |
| Reconciliation of workflow definitions from a folder of files or from a Git repository at start-up, with publication switched on where the environment must follow the source | So production holds what was reviewed, not what was clicked |
| The step that carries reusable activities and decision tables to the next environment and publishes them | A table exports as a file through the API; the pipeline does the rest |
| Connections, settings and secrets with the same names in every environment and different values | So a definition is promoted unchanged |
| A report of open runs per workflow version, by age and by step | So "may they finish" is answered with numbers |
| An agreed, tested procedure for a case that must move to new rules and cannot start again | Moving a run is an operations task with its own controls, not a modelling step |
| Separate rights for changing and for publishing, for workflows and for decision tables | So a release is a decision. See [Control who may start, act, see and change](control-access.md) |

Signs that something is missing:

- A definition is changed by hand in production because the pipeline cannot bring it there.
- Old runs fault after a deployment with an unknown activity or input.
- Nobody can say which version of a decision table a published workflow uses.
- A release waits until "all running instances are finished".

## Elsa 4 capabilities used

- **Working draft and saved versions**: a saved version is an immutable snapshot with a semantic version number. The next major number is used unless the author asks for a specific higher one.
- **Publish, Unpublish, Restore**: publishing a version makes it the one new runs start on. Unpublish stops new starts and leaves open runs and the published content in place.
- **Pinned runs**: a run and its waits stay bound to the exact published content they started on. That content is kept while runs refer to it.
- **Reusable activity versions**: a published workflow stays on the activity version it was published with. A comparison classifies a change and states the smallest version increase it needs.
- **Change exact version** and **Activity definition upgrades**: review and apply a move to a newer activity version, per step or as a plan over many workflows.
- **Dispatch Workflow**: a literal target is fixed at publication of the caller and its inputs are checked then; a computed target is resolved when the step runs.
- **Decision tables**: drafts and immutable numbered published versions. Evaluate Decision binds an exact version or the latest at publication of the workflow, and the workflow carries that content.
- **Persistence mode and incident strategy** are part of the published version.
- **Reconciliation from files or Git**: definitions are read at start-up and can be published in the same step. A file that changes content under an existing version number is not applied, so every change gets a new number.
- **Export**: "Export JSON" and "Export artifact" for a workflow; a decision table as a decision file.

For the life of a single long run, see [Keep a process alive for days or months](long-running-process.md).

## Signs it is going wrong

- A reusable activity is published and nobody knows which workflows still use the old version.
- A decision table is changed and the process shows no change, or changes on a day nobody chose.
- Workflow and decision table reach production on different days.
- A required field is added to an API and existing callers get rejections.
- A run started before the change fails on the first step after its wait.
- Version numbers differ between acceptance and production for the same content.
- Open runs are deleted to "clean up" before a release.

## Checks

- [ ] Every change in the release is marked compatible or breaking.
- [ ] The release note says what happens to runs in flight and who decided it.
- [ ] Every workflow that uses a changed reusable activity or decision table is either published again or left on the old version on purpose.
- [ ] No Evaluate Decision is expected to follow a new table version without a new publication of its workflow.
- [ ] Every workflow started by a computed Dispatch Workflow target keeps its inputs compatible.
- [ ] No input, output or outcome is removed or renamed without a new major version.
- [ ] New fields in an HTTP request are optional, or the change has its own route.
- [ ] Everything an older published version uses stays available while runs of that version exist.
- [ ] Definitions and decision tables in production come from source control through the pipeline.
- [ ] Connections and settings have the same names in every environment.
