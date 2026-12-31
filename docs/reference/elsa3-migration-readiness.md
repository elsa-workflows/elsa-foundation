# Elsa 3 migration readiness: reusable workflows

What to check and change in Elsa 3 workflows **before** exporting them for the Elsa 4 collection import, so that the
import applies and every imported reusable activity publishes and runs. It covers workflows marked **Usable as
activity** (reusable workflows) and the workflows that call them. General conversion rules for every Elsa 3 activity are
in the [Elsa 3 mapping README](../../modules/Elsa3/src/Mapping/README.md#behaviour-worth-knowing).

This page describes the import as of specs 246, 247 and 248 (2026-10-20). JavaScript and Liquid rules for every workflow
are in the README's [Migrating Elsa 3 JavaScript](../../modules/Elsa3/src/Mapping/README.md#migrating-elsa-3-javascript);
this page adds what differs inside a reusable workflow. Each check names the diagnostic code the import reports if it is
not met. Every code comes with a message and guidance
in the API response; this page is the checklist, the response is the authority for one case.

## Incident handling

An explicit Elsa 3 `FaultStrategy` or `ContinueWithIncidentsStrategy` becomes the corresponding Elsa 4 workflow strategy.
Any other strategy type on a workflow is refused with `ELS3-ACTIVITY-WORKFLOW-OPTION-UNSUPPORTED`. In Elsa 3, set the
built-in that comes closest, or clear the option, and export again. To keep the custom handling, write it as an Elsa 4
incident strategy afterwards and select it on the converted workflow. A reusable workflow imports as an activity,
where the calling workflow's strategy applies, so its own is not read.

**The host default.** A workflow that omits the option takes the default of the Elsa 4 host that publishes it, and keeps
it: the strategy is fixed when the workflow is published. In Elsa 3 it took the host's
`IncidentOptions.DefaultIncidentStrategy`, or `FaultStrategy` when the host set none. The unconfigured Elsa 4 host uses
`Fault`, so nothing changes unless the Elsa 3 host set a default. The Elsa 3.6.3 example server sets
`ContinueWithIncidentsStrategy`. When the Elsa 3 host set a default, register the same one on the Elsa 4 host before
publishing:

```csharp
services.AddSingleton(new IncidentStrategyCatalogOptions
{
    DefaultStrategy = IncidentStrategyBuiltIns.ContinueWithIncidentsReference
});
```

Or set the strategy on each workflow in Elsa 3 before exporting, so the converter fixes it on the workflow. The other
workflow options are listed in the mapping README's [behaviour notes](../../modules/Elsa3/src/Mapping/README.md#behaviour-worth-knowing).

## Nulls and missing starting values (S-2)

The [portable null policies](workflow-definition-values.md) are recorded by the converter's explicit
`ApplyElsa3NullPolicies` option, on by default. Export/import keeps the recorded behavior. Turning the option off
uses native rules; the conversion report always identifies the choice. A SetVariable/SetOutput literal null is
retained whatever the target's type, because a variable and an output accept null.

A variable without a starting value converts as it is and starts at null, whatever its type.

Elsa 3 3.6.3 has no required/default metadata on workflow inputs, so its inputs convert as optional. An input that was
not supplied held null there, and it reads null in Elsa 4 too, whatever its type: an optional `DateTime` input keeps
its type and a script can still test it for null.

A variable of a custom type Elsa 4 does not register converts as Any and reports the info
`ELS3-VARIABLE-TYPE-UNREGISTERED`; to keep the type, register it in an Elsa 4 feature and convert again. Elsa 4
keeps each variable, input and output where Elsa 3 did: with the workflow instance, in memory only, or with a custom
driver. The exception is a member that names no driver: Elsa 3 did not save it, and Elsa 4 stores it with the workflow
instance. A custom driver must be ported and registered on the Elsa 4 host, which the info `ELS3-STORAGE-DRIVER-REQUIRED`
reports: [Elsa 3 storage drivers](../migration/elsa3-storage-drivers.md).

A run's saved state is limited to 16 MiB, whatever the database. The state counts as it is before the host compresses
it, so the database column shows less. Elsa 3 had no limit of its own. The state holds the
run's inputs, variables, outputs and the step results it still needs, and a value that is copied from one variable to
another counts twice. The engine's own bookkeeping counts as well, so the data itself has to stay below the 16 MiB. A
run that grows past the limit faults with *The state is too large to store*, which Studio shows under Park details.
The converter cannot see this, because the size depends on the data, so look for workflows that pass whole documents
or large API responses from step to step. Keep such a value outside the run and store a reference to it, or use a
[storage driver](../migration/elsa3-storage-drivers.md#3-goal-b-bulky-or-short-lived-data).

Built-in null audit: WriteLine Text and SendHttpRequest Method now declare the null their implementations already
handle (blank line and GET). URL/path, event name and workflow-definition identifiers still need real values; the
converter retains its existing per-member refusal/default corrections. No type default is invented for a non-nullable
String. Required-with-default CreateUserTask Title/Actions are now optional. Native Microsoft365 CreateEvent date
members and ListEvents StartDateTime/EndDateTime require explicit values rather than unsupported implicit date defaults;
these connector activities have no converter null workaround. Delay Duration retains its declared default.

## Status at a glance

Some limits are permanent differences between Elsa 3 and Elsa 4. Others are gaps in Elsa 4 graph activities that are
tracked and will be lifted; until then, the import refuses the workflow rather than import something that behaves
differently.

| Limit for a reusable workflow | Code | Kind |
|---|---|---|
| No start trigger in the body | `ELS3-REUSABLE-UNSUPPORTED-START-TRIGGER`, `ELS3-REUSABLE-UNSUPPORTED-TRIGGER` | Elsa 4 behaviour |
| No Finish in the body: it would end the whole calling workflow | `ELS3-ACTIVITY-REUSABLE-FINISH-UNSUPPORTED` | Elsa 4 behaviour |
| Set Output names a declared output of the reusable workflow | `ELS3-ACTIVITY-REUSABLE-UNDECLARED-OUTPUT` | Elsa 4 behaviour |
| Outcomes: each Complete names one or several literal outcomes, or computes them in JavaScript (spec 1248); not `done` (several become the Elsa 4 Complete's `outcomes` list, spec 1208) | `ELS3-ACTIVITY-UNSUPPORTED-MODE` | Elsa 4 behaviour |
| End only in the workflow's root flowchart | `ELS3-ACTIVITY-UNSUPPORTED-MODE` | Elsa 4 behaviour |

What this means today: a reusable workflow imports as a reusable activity when its body uses no Finish and signals its
result through **outcomes**. Its body sets its own variables with Set Variable or a script (specs 1244, 1241), sets its
declared outputs with Set Output, and correlates and names the calling workflow with Correlate and Set Name (spec 1244). Its body reads its own inputs, its variables and other activities' results, and captures
outputs into its own variables, as in Elsa 3 (spec 265, [#3027](https://github.com/elsa-workflows/elsa-foundation/issues/3027);
reading an input is proven end to end). It may wait in its body: a Delay, a mid-flow Event and a mid-flow HTTP
Endpoint suspend and resume as in Elsa 3 (proven end to end). A caller reads the outputs its Set Output nodes set (proven
end to end).

**Publish Event and Event, every workflow:** a **Publish Event** wakes the matching Event wait, with or without a
payload, both in a regular workflow and in a reusable activity's body (proven end to end; fixed in
[#3107](https://github.com/elsa-workflows/elsa-foundation/issues/3107)). The Event hands the payload on as its
`Payload` output, which is where an Elsa 3 Event's `Result` converts to. A payload authored as an Elsa 3 `Object`
literal arrives as the text the author typed.

How Elsa 3 runs a reusable workflow matters for the fixes below: inside the execution of the workflow that uses it.
Its variables are its own, but Correlate, Set Name and Finish act on that calling workflow. Elsa 4 keeps that for
Correlate and Set Name (spec 1244), and does not for Finish.

## Checklist per reusable workflow

1. **No trigger.** The workflow does not start from a trigger (such as HTTP Endpoint, Timer, Cron or Event) with
   *Can start workflow* ticked, nested or not. Move the trigger, with the activities it owns, into its own workflow
   that calls the reusable workflow.
   - Allowed: *Can start workflow* ticked on an activity that is not a trigger (a WriteLine, an If, a Flowchart, …). It only
     marks where the flowchart starts, and the import keeps that.
   - A custom activity type the import does not know counts as a trigger. If it is not one, clear *Can start workflow*
     on it and check that the flowchart still starts where it should: Elsa 3 then starts at the first activity nothing
     leads into.
2. **Setting values.** A reusable body holds Set Variable, Set Output, Correlate and Set Name as a workflow does
   (spec 1244, [#3023](https://github.com/elsa-workflows/elsa-foundation/issues/3023)):

   | In the reusable body | In Elsa 4 |
   |---|---|
   | Set Variable | Sets the reusable workflow's own variable for this call. It never reaches the caller's variables. |
   | Set Output | Sets the reusable workflow's declared output for this call, which the caller reads. The name matches a declared output regardless of case, as in Elsa 3; a name the workflow does not declare is refused (`ELS3-ACTIVITY-REUSABLE-UNDECLARED-OUTPUT`): declare the output, or remove the Set Output. An output no Set Output writes reads as null, as in Elsa 3: the converted body starts with one Set Output of null per declared output whose type admits null, and a later Set Output replaces it. |
   | Correlate | Sets the **caller's** correlation id, as in Elsa 3. Waits created before it keep the correlation they captured. |
   | Set Name | Names the **caller's** instance, as in Elsa 3. |
   | HTTP Endpoint with *Headers* or *Query String Data* captured | Converts: the body variable holds the rebuilt value. |
   | Finish | Refused (`ELS3-ACTIVITY-REUSABLE-FINISH-UNSUPPORTED`), see below. |

   **Finish is an Elsa 4 behaviour, not a gap.** In Elsa 3, Finish inside a reusable workflow ends the whole workflow
   that uses it: the caller's other branches are cut off, and the activity never completes or returns its outputs. Elsa 4
   does not carry that over: what an activity does to its caller is visible in the caller's own graph, through the outcomes
   the activity completes with, so a caller's control flow never ends because of something its graph does not show.
   Replace the Finish with a Complete that names a new, declared outcome (for example `Finished`), and in each caller
   connect that outcome to a Finish. Moving the Finish into a regular workflow called by Dispatch or Execute Workflow is
   not equivalent: there it would end the called workflow, not the caller.

   A RunJavaScript script changes the reusable workflow's own variables as in a regular workflow: `setVariable`,
   generated setters and member changes convert (specs 1231 and 1241); see the Elsa 3 mapping README. A script that
   sets one of the reusable workflow's inputs, which Elsa 3 held as a local variable, is refused (`VF-IMP-005`): declare
   a variable, initialize it from the input, and set that variable. Where a variable and an input share a name (Elsa 3
   declared the input as a variable too), a script that mentions that name, or that changes variables other than through
   a generated setter, is refused (`VF-IMP-002`): rename one of the two. No input expression or Liquid assigns a value, and
   no script sets the running workflow's state (`setOutput`, `setInput`, `setResult`, `setCorrelationId`,
   `setWorkflowInstanceName`, Liquid `assign`): that is refused in a reusable workflow (`VF-IMP-005`); use a Set Output,
   Correlate or Set Name activity in the body instead.
3. **Reading values.** A body reads its own values as in Elsa 3 (spec 265): `getInput(...)`, a generated `get{Name}()`
   accessor, `getVariable(...)`, `variables.x`, a property bound to a variable or to another activity's output, and an
   output captured into one of its variables. These convert to the same bindings as in a regular workflow; Liquid
   `Input.x` and `Variables.x` do too, but have not been run in a reusable body yet. A caller's inputs and variables are not
   visible in the body; pass what the body needs as an input.
   - Allowed as before: `getWorkflowInstanceId()` and `getCorrelationId()` read the running workflow instance.
   - Known Elsa 4 limits that apply to every converted workflow, reusable or not: a RunJavaScript result bound straight
     to a typed input (for example a Flow Decision condition) has no automatic conversion and is refused at publish, and
     a converted RunJavaScript without arguments faults when it runs (both tracked as spec 265 follow-ups).
4. **Outcomes.** Each Complete names one or several literal outcomes (several become the Elsa 4 Complete's `outcomes`
   list, spec 1208), or computes them in JavaScript (spec 1248: in a reusable workflow a run whose script names an
   outcome the workflow does not declare faults, where Elsa 3 silently followed nothing; a plain workflow finishes with
   any one name); not an expression in another language, and not `done`, which
   collides with Elsa 4's natural outcome (rename it, and change the callers that route on it). Declare the outcomes on the workflow: an undeclared one is declared anyway with
   `ELS3-BEHAVIOUR-OUTCOME-UNDECLARED`, and a declared one no Complete reaches is dropped with
   `ELS3-BEHAVIOUR-OUTCOME-UNREACHED`. End is allowed only in the workflow's root flowchart.
5. **Version numbers.** If the workflow changed, it has a new version number in Elsa 3. An Elsa 4 version that is
   already imported cannot be replaced; a changed workflow under the same number is refused at publish with
   `ELS3-REUSABLE-IDENTITY-COLLISION`. Elsa 3 version n imports as Elsa 4 version `{n}.{R}.0`, R the converter
   revision: when the converter itself changes, the same export imports again as `{n}.{R+1}.0` beside the earlier
   version, without a store rebuild (#3921).

## When other workflows also start a reusable workflow by its id

Ask the import to create a workflow for it too:
[A reusable workflow that is also started by its id](../../modules/Elsa3/src/Mapping/README.md#a-reusable-workflow-that-is-also-started-by-its-id).

## When a reusable workflow cannot meet the checklist yet

Clear **Usable as activity** on it in Elsa 3 and re-export. It then imports as a regular workflow, where triggers,
variables, inputs, outputs and Set activities convert as usual. Every workflow that used it as an activity must call it
with **Dispatch Workflow** or **Execute Workflow** instead; otherwise that caller is refused with
`ELS3-REUSABLE-UNSUPPORTED-REFERENCE`.

- The import keeps the Elsa 3 definition id as the Elsa 4 workflow definition id, so the dispatching activity's
  definition id stays as it is.
- Publish the called workflow before the caller.
- A child a workflow waits for is cancelled when that workflow is cancelled
  (`ELS3-BEHAVIOUR-WAITED-CHILD-CANCELLED-WITH-PARENT`); Elsa 3 left the child running. A child that must finish
  whatever happens to its caller is dispatched without waiting.
- Execute Workflow starts the child as a workflow of its own in Elsa 4 and waits for it
  (`ELS3-BEHAVIOUR-EXECUTE-WORKFLOW-DURABLE`); Elsa 3 ran the child at once, in the same call that ran the caller. When an
  HTTP request starts the caller, the child no longer runs inside that request: it cannot read it, and a Write HTTP
  Response in the child does not answer it. Move the request and response handling to the caller, and pass values as
  inputs and outputs.
- **A captured Execute Workflow result converts** (spec 1245 FR-010). The converted Dispatch Workflow captures its
  `Output`, the called workflow's named outputs, into the same variable, and every read of that variable is rewritten
  to the Elsa 4 value it stood for. Dispatch Workflow has no `Result` output; its outputs are `Output`, `Status` and
  `ChildWorkflowExecutionId`. `Output` is `{}` unless the child completed.
  The capture is refused (`ELS3-ACTIVITY-OUTPUT-NOT-REPRESENTABLE`) when the variable has another writer, when a read
  uses a member Elsa 3's result did not have, when Liquid reads anything but `.Output`, or when a script in scope
  reads variables by a computed name. The guidance names the read or the writer to change in Elsa 3.
- Correlate, Set Name and Finish now act on the called workflow, not the caller (see item 2 of the checklist).

## Checklist per collection

1. **Complete selection.** Select every reusable version the selected workflows use (`ELS3-REUSABLE-SELECTION-NOT-CLOSED`).
2. **No recursion.** No reusable workflow uses itself, directly or through others (`ELS3-REUSABLE-DEPENDENCY-CYCLE`).
3. **No crosswise versions.** Elsa 4 publishes each workflow's versions oldest first. If an older version of one workflow
   uses a newer version of another while an older version of that one uses a newer version of the first, no order works
   (`ELS3-REUSABLE-DEPENDENCY-CYCLE`). Select fewer versions, for example only the newest of each.
4. **Older versions first.** An older version can be imported only while no newer version of the same workflow is
   published. Import the versions you need together in one apply; an older one added later is refused with
   `activity.version.bump-insufficient`.

## Before the first import (operators)

- For browser-based imports, Studio Workbench enables [`Elsa3ImportStudio` by default](../../studio/README.md#import-from-elsa-3);
  other Studio hosts must load the module and enable its shell feature. Studio shows **Import from Elsa 3** only when
  the selected backend advertises the `elsa.api.elsa3-import` v1 capability with both `import-collections` and
  `apply-drafts` links.
- The backend host composes `Elsa3ImportActivitiesPublishing` (it needs `WorkflowsPublishingApi`); without it, an apply that
  selects a reusable workflow is refused with `ELS3-REUSABLE-PUBLISHING-UNAVAILABLE`.
- Built-in activities come from the host's CLR reconciliation. An activity the host's catalog lacks is refused at
  conversion (`ELS3-ACTIVITY-VERSION-UNAVAILABLE`); one in the catalog but not published is refused at publish with the
  publisher's dependency diagnostic.
- The engineer who applies an import holds `elsa3-import:manage` and `workflows/publishing:manage`, because the apply
  publishes the imported activities.
- Elsa 3 host-level defaults are not carried, because they are not part of a workflow definition and the export does
  not hold them. Examples are a default commit strategy and a default incident strategy registered on the Elsa 3 host.
  Set the Elsa 4 counterpart on the Elsa 4 host or on each converted workflow: the incident strategy as described under
  [Incident handling](#incident-handling), and the persistence mode in place of a commit strategy.

## After an apply

The commit is atomic; publishing is per version. Read the receipt's `publications`, not the sources' dispositions
(`Created` there only means "not published when the commit ran"):

| `status` | Meaning | What to do |
|---|---|---|
| `Published` / `AlreadyPublished` | The version runs as a graph activity. | Nothing. |
| `Refused` | The publisher refused it; `errorCode` and `diagnostics` say why. | Follow the diagnostic's remediation. |
| `NotPublishedDependency` | A version it uses was not published (`blockedBy`). | Fix that version first. |

To finish a partly published import, upload the same export again and apply it under a **new idempotency key**: the
import reuses what it created and publishes only what is missing. A replay of the same key or a status read reports the
current state without publishing.

Review the `warnings` (`ELS3-BEHAVIOUR-*`): they describe where Elsa 4 behaves differently at run time, and they stay on
the receipt.

## Import from a folder at engine start

Instead of uploading, a host can import a folder of Elsa 3 exports every time it starts, with
[`Elsa3JsonReconciliation`](../../modules/Elsa3/src/Activities/Design/Import/Reconciliation/README.md) (spec 235). It
runs the same import, so every check on this page applies, and it also publishes the imported workflows. What differs:

- A workflow the import refuses is skipped with its code, together with every workflow that uses it, and the rest is
  imported. The host log has one warning per skipped workflow and a summary line; set `FailOnUnconvertible` to make
  a skip fail the start instead.
- Two refusals fail the start because the import cannot name the workflow they came from: a credential literal, and
  a changed workflow under an Elsa 3 version that is already imported. Give a changed workflow a new version in Elsa 3.
- Publishing needs no permissions: the startup task publishes in its persistence scope's tenant.
- The folder holds every reusable version the other workflows use (the collection checklist above).

## Step workflow-state body conversion

Spec 1234 adds the three direct workflow-state body setters and pending correlation/name getters documented in the
[converter's supported body contract](../../modules/Elsa3/src/Mapping/README.md#workflow-state-in-supported-script-bodies-spec-1234).
This narrows the historical setter-refusal inventory for supported inline bodies only. Input-expression writes,
`setInput`/`setResult`, structural/background sessions, and running-workflow state set from a script in a reusable body
remain excluded; a reusable body changes that state with its Set Output, Correlate and Set Name activities (spec 1244). A
reusable body's script sets its own variables (spec 1241).
