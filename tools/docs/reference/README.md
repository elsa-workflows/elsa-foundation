# Reference generator

Generates the Reference layer of the Elsa 4 user documentation, `website/docs/reference/`, from the built assemblies.

```
dotnet run --project tools/docs/reference/Elsa.Docs.Reference            # write the pages
dotnet run --project tools/docs/reference/Elsa.Docs.Reference -- --check # exit 1 when a page is out of date
```

`--check` builds the tool and the projects it references, loads their assemblies and compares the pages it would write with
the ones in the repository. It starts no host and runs no tests. It reports a page that is missing, different or no
longer generated, and writes nothing.

## Decision: where the facts come from

**The generator reflects over the built assemblies, through the code Elsa itself uses to describe activities.** It does not
parse source, and it keeps no list of its own.

| Fact | Read from | Why this source |
|---|---|---|
| Activities, display names, categories, versions, inputs, defaults, options, outputs, outcomes, child slots | `ClrAssemblyScanner.Scan` (`essentials/src/Activities/Design/Reconciliation/Clr`), run over this tool's output folder | It is the reflection-only scanner that fills Studio's activity catalog. A page therefore says what Studio shows, including derived facts no attribute states directly: a display name humanized from the class name, a category taken from the assembly name, a version taken from the package, the **Done** rule for value outcomes. |
| Set Variable, Set Output, Set Correlation Id, Set Instance Name, Finish | `IntrinsicAuthoringDescriptorProvider` (`essentials/src/Activities/Design/Api`) | These are engine steps, not CLR classes. Studio's catalog adds them from this provider. |
| Whether the activity can start a workflow | `[TriggerActivity]` on the class, and its `CanStartWorkflow` input when it has one | The catalog marks every CLR activity as an action; the attribute is what the runtime reads. |
| *Not yet run by the default host.* | The kernel host's tables: `Kernel.Native.NativeActivityCatalog`, `NativeActivityShape` and `InstalledActivities.Refusal(Type)` (`essentials/src/Workflows/Runtime`) | Publishing on the default host refuses exactly what these tables refuse. See below. |

Why not the alternatives:

- **A source parse** would have to repeat what the scanner derives (humanized names, assembly categories, inherited
  attributes, version resolution, the outcome rules) and would drift from it.
- **A running host's catalog API** (`GET` on the authoring catalog) gives the same data as the scanner, but needs a host,
  a database and a composed shell. That is too heavy for a check in CI, and a check that depends on a host's composition
  documents that composition, not Elsa.
- **The native activity catalog alone** covers only the activities the kernel runs natively, and has no display names,
  descriptions, defaults or options.

The scanner and the provider are public. The kernel host's shape table and installed-activity check are internal, so
`KernelRules.cs` reads them by reflection. When they move or change shape the generator fails and names what it could
not find, rather than guessing.

### How the default-host marker is decided

The default host runs workflows on the workflow kernel.

- An activity whose type key is in `NativeActivityCatalog.Supported` runs natively. For each of its inputs,
  `NativeActivityShape.RuleFor(key)` decides: no rule and no Native input of that name, or an "unmodelled" rule with a
  reason, means the host refuses a value on that input. The page marks the input. An input that is accepted only as a
  literal (for example Delay's duration) is not marked.
- Any other CLR activity is an installed activity. `InstalledActivities.Refusal(Type)` refuses one that waits, holds child
  activities, or has a credential or connection input. The page marks the whole activity.
- A built-in engine step runs when its key is in `NativeActivityCatalog.Intrinsics`.

The marker says that the host refuses it, never why. The reason is in the publish error.

Not marked, because they depend on how a shell is composed or on what a value holds, not on the activity
(`KernelHostCapabilities`): Timer and Cron need schedules, Delay needs timers, Dispatch Workflow needs child workflows, an
HTTP Endpoint that waits needs wait routes, and a Run JavaScript script that reads or writes workflow variables is refused.

## What it covers

Every CLR activity in an assembly this tool references, except those `ActivityReader.NotPlaceable` lists with a reason,
and the five built-in engine steps.

`Elsa.Docs.Reference.csproj` references every project that declares an `[Activity]` class under `essentials/src` and
`extensions/*/src`. The generator searches the source for such declarations and fails when a project that has one is not
referenced, so a new activity project cannot drop out of the reference unnoticed. An activity class without an
`[Activity]` attribute in a project that has none is not found by that search.

Not covered:

- **GraphActivity** (`Elsa.Activities.Graph.Runtime.Activities.GraphActivity`): the engine's runner for reusable
  activities. You place the reusable activity, which has no fixed page.
- **Reusable activities and agents**: made by users or by an operator at run time, so they have no fixed contract to
  document.
- **Agent activities** (`AgentActivity`, `AgentModelTurn`): not discoverable; the agent provider offers each configured
  agent instead.

## Files

| File | What it does |
|---|---|
| `Elsa.Docs.Reference/Program.cs` | Arguments, `--check` |
| `Elsa.Docs.Reference/Repository.cs` | Finds the repository, checks coverage of activity projects, writes or checks the pages |
| `Elsa.Docs.Reference/ActivityReader.cs` | Reads the activities into one model |
| `Elsa.Docs.Reference/KernelRules.cs` | Reads what the default host refuses |
| `Elsa.Docs.Reference/PageWriter.cs` | Renders the Markdown pages |

Pages are written with LF line endings. `--check` ignores a CRLF checkout.
