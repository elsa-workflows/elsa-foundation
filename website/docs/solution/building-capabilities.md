# Building capabilities

This page is for the platform team: the people who build the building blocks that workflow engineers use. Today the platform team builds them in .NET. The [catalogue of building blocks](../best-practices/building-blocks.md) explains the same building blocks for the workflow engineer. It tells what they are, when you need one and how to ask for it. This page tells how to build them well, and what the practices of the [best-practices guide](../best-practices/README.md) ask for.

## What you can build

| Kind | Use it for | How |
|---|---|---|
| Activity | One technical capability with typed inputs, a typed result and declared outcomes | A class based on `Activity<TResult>`, with `[Activity]`, `[ActivityInput]` and `[Version]`. A shell feature of the package registers each activity with `AddActivity<T>()` or a `RuntimeActivityRegistration`, and `shells.json` composes the feature. Then the host shows it in the toolbox and runs it |
| Connector activity | An activity that calls another system | The connector template (`dotnet new elsa-connector`), based on `ConnectorActivity<TResult>`. It declares its connection with `[ActivityConnection]` and applies it with `ApplyConnectionAsync` before it sends. Add a shell feature that registers the activity. The test project uses `ConnectorHarness` with in-memory connections and secrets |
| Connection | The address and credentials of a system, by name | A named connection in the host, of the right type, with its credentials in a secret store |
| Host function | A named value or a small pure function for JavaScript expressions and Run JavaScript, such as a setting | A host function declaration under a namespace prefix. It takes and returns plain data |
| Script library | Shared functions that workflow engineers call from expressions | A file of functions registered under a namespace in the host's settings |
| Pick list | A fixed set of valid values on an input, such as product codes or connection names | Options on the activity input, or an options provider when the list comes from data |
| Decision activity | A decision that a decision table cannot hold | An activity whose outcomes are the business answers |
| Undo activity | The reverse of an activity that writes | A second activity, designed together with the first |
| Permission | A business permission that a role holds and that an endpoint refers to | A permission registered with the host. Roles hold permissions |
| Start rule | A rule about how many runs can be active, which the three built-in activation strategies cannot express | A class that implements `IWorkflowActivationStrategy`, registered on every host. See [Activation strategies](../essentials/activation-strategies.md) |
| Check on workflows | A rule that every draft must follow, such as a limit on the number of steps | A class that implements `IDraftValidator`. The designer shows the errors that it returns. An error stops publishing, a warning does not. The draft has no step names, description or tags |
| Trigger | A new way to start a run | `ITriggerIndex` for a trigger in the diagram. `IStandaloneTriggerTypeSource` and `AddStandaloneTriggerIngress` for a standalone trigger |
| Event source | A message from outside that belongs to a waiting run | Publish the event through `IWorkflowEvents`, with the reference of the case as the correlation id |
| Scope activity | The same beginning and end around child steps | A class that derives from `CompositeActivity`. No callback runs after a cancel, so it cannot promise its end. See the limits below |
| Reaction to an Elsa event | Work outside a process when a draft of a workflow is saved, copied from a version or discarded | A class that implements `IEventHandler<T>` for `DraftValidated`, `DraftCreated` or `DraftDiscarded`. `DraftCreated` does not fire for a new workflow. A failed handler is only logged |

## Rules for every activity you build

1. **Name it after what the business gets.** For example, "Get policy", not "Run query".
2. **Take business values as inputs.** No address, no credential, no name of a system. Put the common inputs in the `Essential` tier and the rest in `Optional` or `Setting`.
3. **Declare the answers the business acts on as outcomes.** Translate codes into names inside the activity.
4. **Report a failure as a fault** with a stable code, a category and a clear message. Do not return a success flag.
5. **Return a typed result** with the fields that the process uses. If the answer comes from a configurable source, include the name and the version of that source. A rule set or a service with versions is such a source. The workflow can then record them.
6. **Make a repeat harmless.** Use the operation key that the host gives the activity. Then a step that runs again after the host stops unexpectedly does not write twice. Write "safe to repeat" in the description of the activity, because the canvas does not show it.
7. **Keep its contract stable.** A published workflow uses the newest installed version of the activity with the same major number. Within a major version, do not remove or rename an input, output or outcome. Do not add an outcome and do not change a meaning. A change that breaks the contract gets a new major version. The old major version stays installed while workflows and their runs use it. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).
8. **Say when the result is unknown.** If a call timed out, report a fault that says that the write may have happened. Do not report it as "not done".
9. **Use named types.** Use a type such as money or a period, not `object`. Do not take one input with the name "context" or "data".
10. **Return what a later step needs.** Include the data for the undo. Do not write workflow variables from the activity.
11. **Share no data between two calls.** Steps can run at the same time.
12. **Link business records to the run.** An activity that records evidence stores the correlation id or the run id with the record.
13. **Release tests with it.** A workflow engineer cannot debug your activity.

## What the default host does not run yet

The default host refuses to publish a workflow with an installed activity that no composed feature registers. An installed activity that runs in the background, or that has a connection or credential input, runs. Its connection or secret resolves only when the host composes connections and secret resolution. An installed activity with child activities runs if it derives from `CompositeActivity` and you register it with `AddActivity`. It must run in the turn, and it must not have a connection or credential input. The pages of the best-practices guide describe these activities in their designed form. They mark the capability *Not yet run by the default host*.

The default host runs only the incident strategies **Fault**, **ContinueWithIncidents** and **WaitForRetry**. It refuses to publish a workflow with a strategy that you register yourself.

## What the modelling practices ask of you

Each page of the guide has the heading "Building blocks to ask for". It tells which code a workflow engineer can request, and what the request contains. The [catalogue](../best-practices/building-blocks.md) describes each kind. Read both before you build.

The practices also need parts that are not in the toolbox. These parts are of the following kinds:

| Kind | What it is |
|---|---|
| Host setting | A setting of the Elsa host, such as how long it keeps the history of runs |
| Permission | A right that a role holds |
| Agreement | A written agreement with the owner of another system or with callers: fields, answers, keys and versions |
| Report | A view, an export or an alert over many runs or business records |
| Check in the pipeline | A check on every change to a workflow, before you publish it |
| Service | A service or an API outside the host, for a question that needs no process |

### Set the boundaries of one process

Guide: [Set the boundaries of one process](../best-practices/set-the-boundaries.md)

| Part | Kind | You need it when |
|---|---|---|
| Services for queries and calculations that hold no procedure | Service | Many workflows return data and have no decision and no wait |
| Figures per step: how often a person changed the proposal, and why | Report | The owner cannot decide what to automate next |

### Make the diagram readable

Guide: [Make the diagram readable](../best-practices/make-it-readable.md)

| Part | Kind | You need it when |
|---|---|---|
| A check that runs your diagram rules over the exported definitions, in the delivery pipeline | Check in the pipeline | Diagrams grow far above 50 elements, and nobody looks at them before a review |
| A short list of agreed terms and step names for the domain, in the folder of the process | Agreement | The same step has three different names in three diagrams |

### Communicate with others outside the process

Guide: [Communicate with others outside the process](../best-practices/communicate-with-others.md)

| Part | Kind | You need it when |
|---|---|---|
| A named connection per recipient or per kind of recipient | Connection | A script selects the address or message format of the recipient |
| A delivery record per attempt: recipient, reference, time and the answer of the recipient | Report | Nobody can say if a given caller got a given result |
| The reference, the result messages and what a repeat looks like, agreed with each caller | Agreement | A caller cannot match a result to its request |
| A published list of events: the name, the business key that is the correlation id, and the fields of the payload | Agreement | Event names contain a business key, for example a policy number. Or the waiting workflow does not know which fields the payload has |
| One agreed way to write each business key | Agreement | Two workflows write the same key in different ways, for example with and without leading zeros |

### Split a large process

Guide: [Split a large process](../best-practices/split-a-process.md)

| Part | Kind | You need it when |
|---|---|---|
| A named connection to that domain | Connection | A workflow selects a connection or a path with a string to reach another domain |
| A published list of the hand-offs of each domain: request, inputs, outputs, answers, event names | Agreement | A workflow engineer of another domain must open the workflows to know how to use them |
| One source for that list, shared with the product table and with other systems | Agreement | A product has different spellings in different places, or a script maps a product name to a key |
| Access to the product table for its owners | Permission | A new product needs the platform team |
| A check that every workflow id in the product table is published in every environment that uses the table | Check in the pipeline | A product table holds workflow ids for a computed Dispatch Workflow target |
| Reusable activities turned on in the host, to build them and to run them | Host setting | Workflow engineers cannot build, publish or upgrade sub-processes |
| A list of the published workflows and the version of each reusable activity that they use | Report | Nobody knows which callers run which version of a sub-process |

### Keep decision rules out of the flow

Guide: [Keep decision rules out of the flow](../best-practices/keep-rules-out-of-the-flow.md)

| Part | Kind | You need it when |
|---|---|---|
| Decisions enabled in the host | Host setting | Rules are in scripts or settings. Or a person changes a rule with an edit of a workflow |
| Access to the decision tables for the domain experts who own them | Permission | A domain expert asks the workflow engineer what the rule is |
| Import of existing tables in DMN | Host setting | The business already keeps its rules as DMN tables |

### Carry the right data

Guide: [Carry the right data](../best-practices/carry-the-right-data.md)

| Part | Kind | You need it when |
|---|---|---|
| A start request through the API that contains the reference of the caller as the correlation id | Agreement | A script at the start of each workflow makes the correlation id |
| A host default for the persistence mode that fits the organisation | Host setting | Workflows whose workflow engineer chose nothing get a mode that does not fit them |
| A view or report of open runs by age and by step | Report | Nobody can say how many runs are open, or how old the oldest is |

### Separate refusals, exceptions and failures

Guide: [Separate refusals, exceptions and failures](../best-practices/refusals-exceptions-failures.md)

| Part | Kind | You need it when |
|---|---|---|
| A short published list of fault codes and categories | Agreement | Reusable activities use codes and categories that nobody else knows |
| An alert that sends a fault category to the right team | Report | Some fault categories must go to another team |

### Stay consistent across systems

Guide: [Stay consistent across systems](../best-practices/stay-consistent.md)

| Part | Kind | You need it when |
|---|---|---|
| The other system applies a write a maximum of once for each operation key. It undoes the write for that key. It refuses a late write when the undo is already there | Agreement | A workflow uses a scope for a system, but the owner of that system did not agree to this |
| A rule for each caller: it sends a request key with a start and sends the same key on a retry | Agreement | A workflow makes its own identifier for a request at the start. Or a caller must wait and must not retry |
| The agreement with the owner of each system that the system accepts and remembers the operation key | Agreement | A write activity sends a key, but nobody knows if the other system checks it |

### Protect an item from concurrent change

Guide: [Protect an item from concurrent change](../best-practices/protect-an-item.md)

| Part | Kind | You need it when |
|---|---|---|
| The owning system holds the reservation, with a maximum expiry | Agreement | Entities stay blocked until someone clears them by hand |

### Process many items

Guide: [Process many items](../best-practices/process-many-items.md)

| Part | Kind | You need it when |
|---|---|---|
| Standalone triggers in the host, with permissions for who may manage, enable and pause them | Host setting | A script reads a schedule or an "enabled" flag from a setting. Or a schedule is far in the future to mean "off" |

### Give work to people

Guide: [Give work to people](../best-practices/give-work-to-people.md)

| Part | Kind | You need it when |
|---|---|---|
| User tasks in the host, with the inbox and the form editor | Host setting | A workflow creates a ticket in another system through a call and then ends |
| Permissions to read, act on and manage tasks, held by the roles of the business | Permission | People cannot see the tasks that they must decide. Or they can act on tasks of another team |
| Groups that match the teams of the business | Host setting | A task goes to a named person because the team has no group |
| The four-eyes rule: a task access rule that refuses the person who decided the related task, or a check activity with the outcome "Same person" | Permission | A script compares two user ids. Or someone can switch a four-eyes check off |
| Forms, or a form provider for an existing form system | Host setting | A person types a reason or an amount in a free text field without checks |
| A task screen in the business application, through the task API | Agreement | Staff do not work in Studio and decide in another application |

### Record evidence and measure results

Guide: [Record evidence and measure results](../best-practices/evidence-and-measures.md)

| Part | Kind | You need it when |
|---|---|---|
| Host logging sent to places by category, with the run id on every entry | Host setting | Log entries of workflows do not get to the place where the operator looks |
| How long the host keeps run history, and which values it stores | Host setting | The technical history keeps personal data longer than allowed. Or the history is gone before support needs it |
| Dashboards in the host, with the workflow questions and the permission for owners to read them | Host setting | Someone opens runs one by one to calculate an average |
| A dataset for the dashboards over those business records, with result, reason and product as fields | Report | The report of the owner comes from log lines. Or someone counts rejections with a search for a word in a message |
| Figures per milestone over many runs: an export of the run history to the reporting store, or times that the recording activity writes | Report | Every team has its own spreadsheet with its own definition of cycle time |
| Retention of runs and of telemetry that matches the period that the owner reports on | Host setting | Figures change when the host removes old runs |
| The telemetry of the host sent to the built-in receiver or to the monitoring of the organisation, with the logging sent by category | Host setting | The operator cannot watch technical speed and load apart from business measures |

### Change a process with open cases

Guide: [Change a process with open cases](../best-practices/change-with-open-cases.md)

| Part | Kind | You need it when |
|---|---|---|
| The old major version of an activity, installed next to the new one while runs use it | Host setting | A run that started months ago faults because its activity version is not there |
| A release pipeline that takes workflows, reusable activities and decision tables from source control to each environment in a fixed order: tables, reusable activities, workflows | Check in the pipeline | A workflow and its decision table reach production on different days. Or a person changes a definition by hand in production |
| Reconciliation of workflow definitions from a folder of files or a Git repository at start-up, with publication on where the environment must follow the source | Host setting | Production holds what somebody clicked, not what somebody reviewed |
| The pipeline step that takes reusable activities and decision tables to the next environment and publishes them | Check in the pipeline | For the same content, version numbers are different in acceptance and production |
| Connections, settings and secrets with the same names in each environment and different values | Host setting | A person must edit a definition before it can go to the next environment |
| A report of open runs for each workflow version, by age and by step | Report | Nobody knows how many runs a change touches. Or a release waits until "all open runs are finished" |
| A tested procedure for each process, for a case that must move to new rules and cannot start again | Agreement | Before a release, a person deletes or cancels open runs to "clean up" |
| Separate rights to change and to publish, for workflows and for decision tables | Permission | The person who made a change publishes it without a decision. See [Control who may start, act, see and change](control-access.md) |

### Decide what goes first and what happens together

Guide: [Decide what goes first and what happens together](../best-practices/order-and-parallel-work.md)

| Part | Kind | You need it when |
|---|---|---|
| A limit for each connection on calls at the same time, where the other system needs one | Host setting | Parallel paths and parallel runs overload another system |
