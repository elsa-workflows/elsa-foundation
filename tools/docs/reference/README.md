# Reference generator

Generates the Reference layer of the Elsa 4 user documentation, `website/docs/reference/`, from the built assemblies.

```
dotnet run --project tools/docs/reference/Elsa.Docs.Reference            # write the pages and the findings below
dotnet run --project tools/docs/reference/Elsa.Docs.Reference -- --check # exit 1 when a page or the findings are out of date
```

`--check` builds the tool and the projects it references, loads their assemblies and compares what it would write with
what is in the repository. It starts no host and runs no tests. It reports a page that is missing, different or no
longer generated, and a findings block that is out of date, and writes nothing.

## Decision: the activity registration is the source of truth

A feature installs an activity with `services.AddActivity<T>()`. That call derives one descriptor from the class, and
Studio's catalog, publication and the workflow engine all read it. The generator runs the same features and reads the same
registrations, so a page says what a host with those features offers. It keeps no list of facts of its own.

| Fact on a page | Read from | Code |
|---|---|---|
| Which activities exist; names, category, description, inputs, outputs, options, outcomes, child slots, version | The registration's descriptor, through `ClrActivityReconciliationSource`, the source that fills Studio's catalog | `ActivityReader.cs` |
| The engine's own steps, such as Set Variable | The design API's `IBuiltInAuthoringDescriptorProvider` | `ActivityReader.cs` |
| Whether publication refuses the activity | `ActivityRegistration.Unavailable`, on a host that has every capability | `ActivityReader.cs` |
| Default when an input is not set | The default that the input declares, then the value the class gives the property, then the time limit of `[Background]` | `ActivityReader.cs`, `EngineRules.Defaults` |
| How it runs, and its timeout | The descriptor's kind, `WaitsOnTimerOnly` and `Background`; the longest timeout is `BoundedTimeout.OneDay` | `EngineRules.cs` |
| Whether it can start a workflow | The descriptor's `IsTrigger`, and the `CanStartWorkflow` input | `ActivityReader.cs` |

### What the registration does not hold

- **Conditions on the host's composition.** Timer and Cron need schedules, Delay needs timers, Dispatch Workflow needs
  child workflows and an HTTP Endpoint needs request endpoints (`ActivityRuntimeCapabilities`). The pages do not mark them.
- **Refusals that depend on a value.** Publication can refuse one setting or one kind of source on an activity that it
  otherwise accepts. Such a rule is code in a validator, not data, and has no marker.

## Guards

- **Activity projects.** The generator searches `engine/src` and `modules/*/src` for `[Activity]` declarations
  and fails when the project that holds one is not referenced by `Elsa.Docs.Reference.csproj`.
- **Activity registrations.** It fails when an activity class in a referenced assembly is registered by none of the
  features in `EngineRules.Features`.

## What it covers

Every discoverable activity that those features register, and the engine's own steps. Not covered:

- **Reusable activities and agents**: made by users or by an operator at run time, so they have no fixed contract.
- **Limits and feature settings**: the engine's limits and the features' `[ManifestSetting]` options have no pages yet.

## Findings: what Studio offers and the engine does not do

Each finding is a question for the code, not for the pages. The activity pages always state the engine's behaviour. The
generator writes this list; do not edit it.

<!-- generated:findings:start -->
6 findings on 6 activities. The pages state the engine's behaviour.

**BPMN Decision** (`Elsa.BpmnDecision`)

- Studio offers it, but publication refuses it: This host cannot execute BPMN activities on the workflow engine. Choose a workflow activity instead.

**BPMN Process** (`Elsa.BpmnProcess`)

- Studio offers it, but publication refuses it: This host cannot execute BPMN activities on the workflow engine. Choose a workflow activity instead.

**Compensate** (`Elsa.Compensate`)

- Studio offers it, but publication refuses it: Compensation is unavailable on the workflow engine. Replace this activity to publish the workflow.

**Compensation Scope** (`Elsa.CompensationScope`)

- Studio offers it, but publication refuses it: Compensation is unavailable on the workflow engine. Replace this activity to publish the workflow.

**Confirm** (`Elsa.Confirm`)

- Studio offers it, but publication refuses it: Compensation is unavailable on the workflow engine. Replace this activity to publish the workflow.

**Read Line** (`Elsa.ReadLine`)

- Studio offers it, but publication refuses it: This host has no interactive console for Read Line. Choose an input or a form instead.
<!-- generated:findings:end -->

## Files

| File | What it does |
|---|---|
| `Elsa.Docs.Reference/Program.cs` | Arguments, `--check` |
| `Elsa.Docs.Reference/Repository.cs` | Finds the repository, checks coverage of activity projects, writes or checks the pages and the findings block |
| `Elsa.Docs.Reference/ActivityReader.cs` | Turns the registrations and the engine's own steps into page entries |
| `Elsa.Docs.Reference/EngineRules.cs` | Runs the features that register activities; reads defaults, refusals and how an activity runs |
| `Elsa.Docs.Reference/PageWriter.cs` | Renders the Markdown pages and the findings |

Pages are written with LF line endings. `--check` ignores a CRLF checkout.
