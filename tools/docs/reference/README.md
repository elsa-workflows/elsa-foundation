# Reference generator

Generates the Reference layer of the Elsa 4 user documentation, `website/docs/reference/`, from the built assemblies.

```
dotnet run --project tools/docs/reference/Elsa.Docs.Reference            # write the pages and the findings below
dotnet run --project tools/docs/reference/Elsa.Docs.Reference -- --check # exit 1 when a page or the findings are out of date
```

`--check` builds the tool and the projects it references, loads their assemblies and compares what it would write with
what is in the repository. It starts no host and runs no tests. It reports a page that is missing, different or no
longer generated, and a findings block that is out of date, and writes nothing.

## Decision: the workflow kernel is the source of truth

**What the reference says an activity does is what the workflow kernel does.** The default host runs workflows on the
kernel, and organisations may build their own designers on top of it, so the kernel's definition is the one that matters.
The design-time catalog that fills Studio is read only for what the kernel does not define. Both are read by reflection
over the built assemblies, through the code Elsa itself uses; the generator keeps no list of facts of its own.

| Fact on a page | Read from | Code |
|---|---|---|
| Whether the default host runs the activity | The kernel host: `NativeActivityCatalog.Supported` and `.Intrinsics`, and `InstalledActivities.Refusal(Type)` for any other .NET activity | `KernelRules.cs` |
| Whether it refuses a value on an input | `NativeActivityShape.RuleFor(key)`: no rule and no Native input of that name, or an "unmodelled" rule with a reason | `KernelRules.cs` |
| Default when an input is not set | The host's absent defaults (`NativeActivityShape.AbsentDefaults`), then the timeout of `[Background]`, then the value the Native activity's property starts with. For an installed .NET activity: the value its class gives the property | `KernelRules.cs` |
| Inputs a workflow does not set | The Native activity's `[Input]` properties that no authored input reaches, with the value the host binds or the property's start value. Switch's `Mode`, which the host fills from the Switch's match mode, is tied to `Switch.ModeInput`, `MatchFirst` and `MatchAny` | `KernelRules.cs` |
| Outcomes | The catalog's declared outcomes, plus every outcome the Native activity declares as a constant (`Outcome`, `…Outcome`) and the timeout outcome of `[Background]` | `KernelRules.cs`, `ActivityReader.cs` |
| Outcomes the kernel decides in code | Switch's per-case outcomes, tied to `Switch.CaseSlot` and `Switch.MatchAny`: the generator fails when they change | `KernelRules.OutcomeNotes` |
| How it runs, and its timeout | `[Background]` (job, default timeout, timeout outcome, `ActivityTimeouts.MaxTimeout`), `[TimerWait]`, a stateful or composite base class | `KernelRules.cs` |
| Which outputs a workflow may read | `NativeActivityShape.Results`: a result read the host maps, maps in part (only some members) or refuses | `KernelRules.cs` |
| Which activities exist; display name, category, description, input and output names, types, options, required flags, child slots | The design-time catalog: `ClrAssemblyScanner.Scan` over this tool's output folder, and `IntrinsicAuthoringDescriptorProvider` for Set Variable and the other engine steps | `ActivityReader.cs` |
| Version and package | The catalog's version resolution (`[Version]`, else the package version), and the assembly name | `ActivityReader.cs` |
| Whether it can start a workflow | `[TriggerActivity]` on the class, and its `CanStartWorkflow` input (`Kernel.Native.NativeStartTriggers.Input`) | `ActivityReader.cs` |

Why not the alternatives:

- **The catalog alone** says what a designer offers, not what runs. It misses outcomes, defaults and timeouts the kernel
  applies (Send HTTP Request's `ResponseTooLarge` and 60-second timeout), and offers inputs the kernel refuses.
- **The kernel alone** cannot make a page: it has no display names, categories, descriptions or authored input names, and
  most of its outcomes are decided in code rather than declared.
- **A source parse** would repeat what the scanner and the kernel's tables already compute, and drift from them.
- **A running host's catalog API** needs a host, a database and a composed shell: too heavy for a check in CI.

The kernel host's shape table and installed-activity check are internal, so `KernelRules.cs` reads them by reflection.
When they move or change shape the generator fails and names what it could not find, rather than guessing.

### What the kernel does not hold as data

- **A complete outcome list.** The kernel declares some outcomes as constants; others (If's True and False, Dispatch
  Workflow's statuses, a Finish's named outcome) are decided in code. Those come from the catalog, so an outcome the
  kernel produces in code but neither declares nor the catalog lists cannot be found.
- **Conditions on the host's composition.** Timer and Cron need schedules, Delay needs timers, Dispatch Workflow needs
  child workflows, an HTTP Endpoint that waits needs wait routes (`KernelHostCapabilities`), and a Run JavaScript script
  that reads or writes workflow variables is refused. These depend on the shell or on the script, not on the activity,
  and the pages do not mark them.

## Guards

- **Activity projects.** The generator searches `essentials/src` and `extensions/*/src` for `[Activity]` declarations
  and fails when the project that holds one is not referenced by `Elsa.Docs.Reference.csproj`.
- **Kernel activities.** It fails when an activity in `NativeActivityCatalog.Supported` or `.Intrinsics` has no page.
- **Kernel definitions.** It fails when the shape table, the installed-activity check, a Native activity's constructor or
  the members behind Switch's per-case outcomes and its mode cannot be found.

## What it covers

Every CLR activity in an assembly this tool references, except those `ActivityReader.NotPlaceable` lists with a reason,
and the five built-in engine steps. Not covered:

- **GraphActivity** (`Elsa.Activities.Graph.Runtime.Activities.GraphActivity`): the engine's runner for reusable
  activities. You place the reusable activity, which has no fixed page.
- **Reusable activities and agents**: made by users or by an operator at run time, so they have no fixed contract.
- **Agent activities** (`AgentActivity`, `AgentModelTurn`): not discoverable; the agent provider offers each configured
  agent instead.
- **Limits and feature settings**: the kernel's limits (`NativeExecutionOptions`, `NativeHttpOptions.MaxResponseBytes`,
  `NativeLabels.MaxValueBytes`) and the features' `[ManifestSetting]` options have no pages yet.

## Findings: where Studio's catalog and the kernel disagree

Each finding is a question for the code, not for the pages: keep the difference, change the kernel, or change what the
catalog offers. The activity pages always state the kernel's behaviour. The generator writes this list; do not edit it.

<!-- generated:findings:start -->
50 findings on 29 activities. The pages state the kernel's behaviour.

**BPMN Process** (`Elsa.BpmnProcess`)

- Studio offers it, but the default host does not run it.

**Compensation Scope** (`Elsa.CompensationScope`)

- Studio offers it, but the default host does not run it.

**For Each** (`Elsa.ForEach`)

- Input **Expose Index** (`ExposeIndex`): Studio offers it, but the kernel ignores it.

**Switch** (`Elsa.Switch`)

- Outcomes: one outcome per case, named after the case's label. With the mode `MatchAny`, every matching case's label. Studio's catalog does not describe this.

**Http Endpoint** (`Elsa.HttpEndpoint`)

- Input **Start new workflows** (`CanStartWorkflow`): Studio fills in no value; the kernel uses `false` when it is not set.
- Input **Supported Methods** (`SupportedMethods`): Studio fills in no value; the kernel uses `GET` when it is not set.
- Input **Response mode** (`ResponseMode`): Studio offers it, but the default host refuses a value on it.
- Input **Authorize** (`Authorize`): Studio offers it, but the default host refuses a value on it.
- Input **Policy** (`Policy`): Studio offers it, but the default host refuses a value on it.
- Input **Request Timeout** (`RequestTimeout`): Studio offers it, but the default host refuses a value on it.
- Input **Request Size Limit** (`RequestSizeLimit`): Studio offers it, but the default host refuses a value on it.
- Input **File size limit** (`FileSizeLimit`): Studio offers it, but the default host refuses a value on it.
- Input **Allowed file extensions** (`AllowedFileExtensions`): Studio offers it, but the default host refuses a value on it.
- Input **Blocked file extensions** (`BlockedFileExtensions`): Studio offers it, but the default host refuses a value on it.
- Input **Allowed MIME types** (`AllowedMimeTypes`): Studio offers it, but the default host refuses a value on it.
- Output **Request** (`Request`): the default host lets a workflow read only `method` of it.
- Output **Files** (`Files`): Studio offers it, but the default host refuses a read of it.
- Output **File** (`File`): Studio offers it, but the default host refuses a read of it.

**Send Http Request** (`Elsa.SendHttpRequest`)

- Input **Timeout** (`Timeout`): Studio fills in no value; the kernel uses `60 seconds` when it is not set.
- The whole result: the default host refuses a read of it; read its outputs instead.
- Outcome **ResponseTooLarge**: the kernel can end on it, but Studio does not list it.

**Write Http Response** (`Elsa.WriteHttpResponse`)

- Output **Status Code** (`StatusCode`): Studio offers it, but the default host refuses a read of it.
- Output **Headers** (`Headers`): Studio offers it, but the default host refuses a read of it.
- Output **Body** (`Body`): Studio offers it, but the default host refuses a read of it.
- Output **Content Type** (`ContentType`): Studio offers it, but the default host refuses a read of it.
- The whole result: the default host refuses a read of it; read its outputs instead.

**Create Event** (`Elsa.Integrations.Connectors.Microsoft365.Activities.CreateEvent`)

- Studio offers it, but the default host does not run it.

**Download File** (`Elsa.Integrations.Connectors.Microsoft365.Activities.DownloadFile`)

- Studio offers it, but the default host does not run it.

**Get User** (`Elsa.Integrations.Connectors.Microsoft365.Activities.GetUser`)

- Studio offers it, but the default host does not run it.

**List Events** (`Elsa.Integrations.Connectors.Microsoft365.Activities.ListEvents`)

- Studio offers it, but the default host does not run it.

**List Messages** (`Elsa.Integrations.Connectors.Microsoft365.Activities.ListMessages`)

- Studio offers it, but the default host does not run it.

**Post Teams Channel Message** (`Elsa.Integrations.Connectors.Microsoft365.Activities.PostTeamsChannelMessage`)

- Studio offers it, but the default host does not run it.

**Send Mail** (`Elsa.Integrations.Connectors.Microsoft365.Activities.SendMail`)

- Studio offers it, but the default host does not run it.

**Upload File** (`Elsa.Integrations.Connectors.Microsoft365.Activities.UploadFile`)

- Studio offers it, but the default host does not run it.

**Event** (`Elsa.Event`)

- Input **Correlation ID** (`CorrelationId`): Studio offers it, but the default host refuses a value on it.
- Input **Match deadline** (`ExpiresAt`): Studio offers it, but the default host refuses a value on it.

**Publish Event** (`Elsa.PublishEvent`)

- Input **Correlation ID** (`CorrelationId`): Studio offers it, but the default host refuses a value on it.
- Input **Is Local Event** (`IsLocalEvent`): Studio offers it, but the default host refuses a value on it.

**Bulk Dispatch Workflows** (`Elsa.BulkDispatchWorkflows`)

- Studio offers it, but the default host does not run it.

**Cron** (`Elsa.Cron`)

- The whole result: the default host refuses a read of it; read its outputs instead.

**Timer** (`Elsa.Timer`)

- The whole result: the default host refuses a read of it; read its outputs instead.

**Run JavaScript** (`Elsa.RunJavaScript`)

- The whole result: the default host refuses a read of it; read its outputs instead.

**Add Reaction** (`Elsa.Integrations.Connectors.Slack.Activities.AddReaction`)

- Studio offers it, but the default host does not run it.

**List Channels** (`Elsa.Integrations.Connectors.Slack.Activities.ListChannels`)

- Studio offers it, but the default host does not run it.

**Lookup Channel** (`Elsa.Integrations.Connectors.Slack.Activities.LookupChannel`)

- Studio offers it, but the default host does not run it.

**Lookup User By Email** (`Elsa.Integrations.Connectors.Slack.Activities.LookupUserByEmail`)

- Studio offers it, but the default host does not run it.

**Reply In Thread** (`Elsa.Integrations.Connectors.Slack.Activities.ReplyInThread`)

- Studio offers it, but the default host does not run it.

**Send Message** (`Elsa.Integrations.Connectors.Slack.Activities.SendMessage`)

- Studio offers it, but the default host does not run it.

**Update Message** (`Elsa.Integrations.Connectors.Slack.Activities.UpdateMessage`)

- Studio offers it, but the default host does not run it.

**Upload File** (`Elsa.Integrations.Connectors.Slack.Activities.UploadFile`)

- Studio offers it, but the default host does not run it.
<!-- generated:findings:end -->

## Files

| File | What it does |
|---|---|
| `Elsa.Docs.Reference/Program.cs` | Arguments, `--check` |
| `Elsa.Docs.Reference/Repository.cs` | Finds the repository, checks coverage of activity projects, writes or checks the pages and the findings block |
| `Elsa.Docs.Reference/ActivityReader.cs` | Reads the activities and joins the kernel's definition with the catalog's |
| `Elsa.Docs.Reference/KernelRules.cs` | Reads the workflow kernel's definitions |
| `Elsa.Docs.Reference/PageWriter.cs` | Renders the Markdown pages and the findings |

Pages are written with LF line endings. `--check` ignores a CRLF checkout.
