# Building capabilities

This page is for the platform team: the people who build the building blocks that workflow engineers use. Today the platform team builds them in .NET. [Extending the toolbox](extending-the-toolbox.md) explains the same building blocks for the workflow engineer. It tells what they are, when you need one and how to ask for it. This page tells how to build them well, and what the practices of the [best-practices guide](../best-practices/README.md) ask for.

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

## Rules for every activity you build

1. **Name it after what the business gets.** For example, "Get policy", not "Run query".
2. **Take business values as inputs.** No address, no credential, no name of a system. Put the common inputs in the `Essential` tier and the rest in `Optional` or `Setting`.
3. **Declare the answers the business acts on as outcomes.** Translate codes into names inside the activity.
4. **Report a failure as a fault** with a stable code, a category and a clear message. Do not return a success flag.
5. **Return a typed result** with the fields that the process uses. If the answer comes from a configurable source, include the name and the version of that source. A rule set or a service with versions is such a source. The workflow can then record them.
6. **Make a repeat harmless.** Use the operation key that the host gives the activity. Then a step that runs again after the host stops unexpectedly does not write twice. Write "safe to repeat" in the description of the activity, because the canvas does not show it.
7. **Keep its contract stable.** A published workflow uses the newest installed version of the activity with the same major number. Within a major version, do not remove or rename an input, output or outcome. Do not add an outcome and do not change a meaning. A change that breaks the contract gets a new major version. The old major version stays installed while workflows and their runs use it. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).
8. **Release tests with it.** A workflow engineer cannot debug your activity.

## What the default host does not run yet

The default host refuses to publish a workflow with an installed activity that no composed feature registers. An installed activity that runs in the background, or that has a connection or credential input, runs. Its connection or secret resolves only when the host composes connections and secret resolution. An installed activity with child activities runs if it derives from `CompositeActivity` and you register it with `AddActivity`. It must run in the turn, and it must not have a connection or credential input. The pages of the best-practices guide describe these activities in their designed form. They mark the capability *Not yet run by the default host*.

## What the modelling practices ask of you

Workflow engineers model a process with the practices of the best-practices guide. The tables below list what each subject can need from you. The how-to pages in this section have their own tables.

### Scope a process before you draw it

Guide: [Set the boundaries of one process](../best-practices/set-the-boundaries.md)

| Building block | Kind | You need it when |
|---|---|---|
| The triggers the start events need, with standalone triggers in the host | Trigger | The process starts with steps that get what the trigger should deliver |
| Services for queries and calculations that hold no procedure | Service | Many workflows return data and have no decision and no wait |
| Activities for the technical steps the main path uses | Activity | The first diagram cannot be the main path alone, because technical steps fill it |
| User task forms that show a proposal and take a correction | Activity | Every case goes to a person because there is no way to show a proposal |
| A controlled owner tag, such as an owning team, with the agreed owners as its values | Pick list | Nobody can list the workflows of one owner |
| Figures per step: how often a person changed the proposal, and why | Report | The owner cannot decide what to automate next |

### Draw a diagram people can read

Guide: [Make the diagram readable](../best-practices/make-it-readable.md)

| Building block | Kind | You need it when |
|---|---|---|
| Activities with a business display name and a short description | Activity | Steps carry the name of their activity type, with or without a number |
| Activities that return a result in the shape the next step needs, and connector activities that do their own lookup, token and mapping | Connector activity | The same three steps come before every call to a system. Or more than one step in ten sets a variable or runs a script |
| Activities with declared outcomes that carry business names | Activity | Paths are named after status codes because the activity returns a code |
| A check that runs your diagram rules over the exported definitions, in the delivery pipeline | Check in the pipeline | Diagrams grow far above 50 elements, and nobody looks at them before a review |
| A short list of agreed terms and step names for the domain, in the folder of the process | Agreement | The same step has three different names in three diagrams |

### Report the result to whoever started the process

Guide: [Ask, tell and listen](../best-practices/ask-tell-listen.md)

| Building block | Kind | You need it when |
|---|---|---|
| A call-back activity per kind of caller, named after the business act, such as "Report result to intermediary". Outcomes: "Delivered", "Not delivered", and "Refused" if the recipient can refuse a report | Connector activity | The workflow builds the report from a mapping, a token step and an HTTP call |
| A named connection per recipient or per kind of recipient | Connection | A script selects the address or message format of the recipient |
| Repeated attempts for short failures inside the call-back activity, before it ends with "Not delivered" | Connector activity | A single failed call ends the report, or the workflow engineer draws the retries in the workflow |
| The [operation key](../glossary.md#operation-key) sent with the report, so the recipient can drop a second copy | Connector activity | A recipient gets the same result twice and acts on it twice |
| A delivery record per attempt: recipient, reference, time and the answer of the recipient | Report | Nobody can say if a given caller got a given result |
| The reference, the result messages and what a repeat looks like, agreed with each caller | Agreement | A caller cannot match a result to its request |

### Start work in another domain and learn the result

Guide: [Split a large process](../best-practices/split-a-process.md)

| Building block | Kind | You need it when |
|---|---|---|
| A connector activity per operation of a domain that runs elsewhere, named after the request: "Register party" | Connector activity | A workflow builds a query or message of another domain by hand. Or one generic "call other domain" step takes the kind of request as an input |
| A named connection to that domain | Connection | A workflow selects a connection or a path with a string to reach another domain |
| Named types for the request and the result of each hand-off | Activity | Two domains each hold a copy of the message format of the other domain |
| An event source for results that arrive from outside the host | Trigger | A caller polls another domain to know whether its request is complete |
| A published list of the hand-offs of each domain: request, inputs, outputs, answers, event names | Agreement | A workflow engineer of another domain must open the workflows to know how to use them |

### Make a business decision

Guide: [Keep decision rules out of the flow](../best-practices/keep-rules-out-of-the-flow.md)

| Building block | Kind | You need it when |
|---|---|---|
| Decisions enabled in the host | Host setting | Rules are in scripts or settings. Or a person changes a rule with an edit of a workflow |
| Access to the decision tables for the domain experts who own them | Permission | A domain expert asks the workflow engineer what the rule is |
| A decision activity per decision that a table cannot hold, with the answers as declared outcomes | Decision activity | An activity returns a numeric status, and every workflow that uses it has the same Switch on the same numbers |
| The reasons and the rule set version in the result of a decision activity | Decision activity | A service decides and the workflow receives only yes or no |
| Activities whose typed results hold the facts that decisions need | Activity | A script or a mapping produces a flag, and a decision in the diagram reads only that flag |
| Import of existing tables in DMN | Host setting | The business already keeps its rules as DMN tables |

### Vary behaviour per product or party

Guide: [Split a large process](../best-practices/split-a-process.md)

| Building block | Kind | You need it when |
|---|---|---|
| The product list as a pick list on every activity input that takes a product | Pick list | A person types a product name into a condition or an input |
| One source for that list, shared with the product table and with other systems | Agreement | A product has different spellings in different places, or a script maps a product name to a key |
| Activities whose per-product behaviour is an input, with the allowed values as a pick list | Activity | A Switch around a step chooses how the process does that step |
| Access to the product table for its owners | Permission | A new product needs the platform team |
| The published workflows as a list, offered when someone makes a row of the product table | Pick list | A person types a workflow id into the product table by hand |
| A check that every workflow id in the product table is published in every environment that uses the table | Check in the pipeline | A product table holds workflow ids for a computed Dispatch Workflow target |

### Build a process from sub-processes

Guide: [Split a large process](../best-practices/split-a-process.md)

| Building block | Kind | You need it when |
|---|---|---|
| An activity for each technical step that the sub-processes need: a call, a mapping, a lookup | Activity | A reusable activity has a technical name, a fixed technical input and output, no business decision and many callers |
| A setting for a value that each caller gives in the same way | Setting | Callers give the same constant to a reusable activity each time |
| Named types for the values that cross a boundary | Activity | Inputs and outputs have the type "object" because no named type exists |
| Reusable activities turned on in the host, to build them and to run them | Host setting | Workflow engineers cannot build, publish or upgrade sub-processes |
| A list of the published workflows and the version of each reusable activity that they use | Report | Nobody knows which callers run which version of a sub-process |

### Keep process context through the steps

Guide: [Carry the right data](../best-practices/carry-the-right-data.md)

| Building block | Kind | You need it when |
|---|---|---|
| Named types for the business facts, such as a policy number, money and a period | Activity | Variables have the type "object" because Studio does not offer the correct type |
| Activities that take business values as inputs and never a "context" | Activity | An activity has one input with the name "context", "data" or "request" |
| A start request through the API that contains the reference of the caller as the correlation id | Agreement | A script at the start of each workflow makes the correlation id |

### Tell failure from rejection

Guide: [Separate refusals, exceptions and failures](../best-practices/refusals-exceptions-failures.md)

| Building block | Kind | You need it when |
|---|---|---|
| Activities that declare their business outcomes | Activity | A decision after a step tests a success flag or a status code that the activity returned |
| Activities that fault with a stable code, a category and a clear message | Activity | Operators cannot sort the incidents. Or the same failure has different codes in different places |
| A short published list of fault codes and categories | Agreement | Reusable activities use codes and categories that nobody else knows |
| An undo activity for each activity that writes to another system | Undo activity | A write needs an undo when a later step fails, and somebody draws the undo by hand |
| A custom incident strategy, when the two built-in strategies do not fit | Host setting | Some fault categories must go to another team |
| A scope activity for a duty that the workflow must do, however the work inside it ends | Activity | A reservation must be released on each way out. See [Protect an item from concurrent change](../best-practices/protect-an-item.md) |

### Undo partial work

Guide: [Stay consistent across systems](../best-practices/stay-consistent.md)

| Building block | Kind | You need it when |
|---|---|---|
| An undo activity for each activity that writes to another system | Undo activity | A write activity exists without an undo activity. Or a failure message asks for manual intervention |
| Writes and undos that use the operation key from the host | Activity | A repeat after a crash or a retry writes twice |
| An undo that works if the write happened or not | Undo activity | An undo activity fails when it has nothing to undo |
| A fault with the category `outcome-unknown`, when a call timed out and the activity cannot know if the write happened | Activity | The workflow treats a write with an uncertain result as not done, and leaves it in place |
| A result on the write activity that contains what the undo needs | Activity | You cannot bind the undo to the result of its step |
| The other system applies a write a maximum of once for each operation key. It undoes the write for that key. It refuses a late write when the undo is already there | Agreement | A workflow uses a scope for a system, but the owner of that system did not agree to this |

### Protect an entity from concurrent change

Guide: [Protect an item from concurrent change](../best-practices/protect-an-item.md)

| Building block | Kind | You need it when |
|---|---|---|
| Write activities that refuse an outdated write and report it as an outcome | Activity | A workflow reserves an entity only to prevent the overwrite of a change |
| **Reserve** with the outcomes Reserved and In use | Activity | A conflict shows as a failure with an incident. Someone closes these incidents every day |
| An expiry on Reserve with a sensible default and an upper limit | Activity | A workflow gives an expiry far in the future. The activity demands an expiry and has no default |
| **Release** that succeeds when the reservation is already gone or expired | Undo activity | A second release, or a release after the expiry, faults |
| A reservation result that Release takes as input | Activity | The workflow copies a token through variables to get it to Release |
| **Hold reservation**: takes the reservation, returns it, and does nothing else | Activity | A compensation scope has no first step to carry Release as its undo |
| One scope activity that reserves, runs the steps inside it, and releases at each end of these steps | Activity | Several workflows use the reserve-and-release pattern. Or one workflow has Release in several places |
| The owning system holds the reservation, with a maximum expiry | Agreement | Entities stay blocked until someone clears them by hand |

### Survive a repeated request

Guide: [Stay consistent across systems](../best-practices/stay-consistent.md)

| Building block | Kind | You need it when |
|---|---|---|
| Write activities that send the operation key of the step to the other system, and say "safe to repeat" in their description | Activity | A run fails with "already exists" from another system. Or a write activity sends no key that the other system can recognise |
| A registration activity per kind of business request, with the outcomes Registered and Already registered | Activity | Two runs exist for one business request. Or a script searches earlier records to know if a request is new |
| An "imported before?" check that reads the system of record | Activity | An import stops at the first known file |
| A rule for each caller: it sends a request key with a start and sends the same key on a retry | Agreement | A workflow makes its own identifier for a request at the start. Or a caller must wait and must not retry |
| The agreement with the owner of each system that the system accepts and remembers the operation key | Agreement | A write activity sends a key, but nobody knows if the other system checks it |

### Run a job over many items

Guide: [Process many items](../best-practices/process-many-items.md)

| Building block | Kind | You need it when |
|---|---|---|
| A selection activity per source, which returns a batch of at most 1,000 item keys and the outcome "No more items" | Activity | A script in the job workflow moves a page number or a cursor forward |
| A selection that marks the items it gives out, or that selects by a state that the per-item workflow changes | Activity | A second run takes the same items as the first |
| "Open job run" with the outcomes Opened and Already running, and a job run record behind it | Activity | Two runs of one job overlap. Or the process must act on a second start, and Singleton only refuses it |
| "Record item result", which stores the result with the job reference | Activity | The job workflow adds results to a list variable after every item |
| "Summarise job run", which returns the totals for a job reference | Activity | The only report of a job is "started" |
| Standalone triggers in the host, with permissions for who may manage, enable and pause them | Host setting | A script reads a schedule or an "enabled" flag from a setting. Or a schedule is far in the future to mean "off" |

### Hand a case to a person and continue

Guide: [Give work to people](../best-practices/give-work-to-people.md)

| Building block | Kind | You need it when |
|---|---|---|
| User tasks in the host, with the inbox and the form editor | Host setting | A workflow creates a ticket in another system through a call and then ends |
| Permissions to read, act on and manage tasks, held by the roles of the business | Permission | People cannot see the tasks that they must decide. Or they can act on tasks of another team |
| Groups that match the teams of the business | Host setting | A task goes to a named person because the team has no group |
| The four-eyes rule: a task access rule that refuses the person who decided the related task, or a check activity with the outcome "Same person" | Permission | A script compares two user ids. Or someone can switch a four-eyes check off |
| Forms, or a form provider for an existing form system | Host setting | A person types a reason or an amount in a free text field without checks |
| Activities that get what a task refers to | Activity | The workflow copies the whole case, with all documents, into the task |
| A task screen in the business application, through the task API | Agreement | Staff do not work in Studio and decide in another application |

### Leave a business audit trail

Guide: [Record evidence and measure results](../best-practices/evidence-and-measures.md)

| Building block | Kind | You need it when |
|---|---|---|
| A recording activity for the system of record, named after the business event or with the event as an input | Activity | A business event must be visible later. Or a script makes a "history" object and sends it at the end |
| The recording activity uses the [operation key](../glossary.md#operation-key) | Activity | Always: a repeated step must not record the event twice |
| Results that name the system that answered and its version, for calls to services and rule engines | Activity | The workflow cannot tell which version of a service or rule set answered |
| A decision activity that returns the rule set, its version and the reasons, when another system makes the decision | Decision activity | A service decides, and the workflow receives only yes or no |
| Host logging sent to places by category, with the run id on every entry | Host setting | Log entries of workflows do not get to the place where the operator looks |
| How long the host keeps run history, and which values it stores | Host setting | The technical history keeps personal data longer than allowed. Or the history is gone before support needs it |
| A link from a business record to the run, such as the run id or correlation id stored with the record | Activity | Nobody can trace a question about a case to the technical history |

### Measure the process

Guide: [Record evidence and measure results](../best-practices/evidence-and-measures.md)

| Building block | Kind | You need it when |
|---|---|---|
| Dashboards in the host, with the workflow questions and the permission for owners to read them | Host setting | Someone opens runs one by one to calculate an average |
| A recording activity that stores the business result, its reason, the milestone times and the correlation id | Activity | A workflow makes counters or timestamps in variables and sends them to another place at the end |
| A dataset for the dashboards over those business records, with result, reason and product as fields | Report | The report of the owner comes from log lines. Or someone counts rejections with a search for a word in a message |
| Figures per milestone over many runs: an export of the run history to the reporting store, or times that the recording activity writes | Report | Every team has its own spreadsheet with its own definition of cycle time |
| Retention of runs and of telemetry that matches the period that the owner reports on | Host setting | Figures change when the host removes old runs |
| The telemetry of the host sent to the built-in receiver or to the monitoring of the organisation, with the logging sent by category | Host setting | The operator cannot watch technical speed and load apart from business measures |
| Fixed lists for reasons, as outcomes or as values of a decision table | Pick list | Rejection reasons are free text |

### Change a process that has runs in flight

Guide: [Change a process with open cases](../best-practices/change-with-open-cases.md)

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

### Wait for something outside the workflow

Guide: [Ask, tell and listen](../best-practices/ask-tell-listen.md)

| Building block | Kind | You need it when |
|---|---|---|
| A published list of events: the name, the business key that is the correlation id, and the fields of the payload | Agreement | Event names contain a business key, for example a policy number. Or the waiting workflow does not know which fields the payload has |
| One agreed way to write each business key | Agreement | Two workflows write the same key in different ways, for example with and without leading zeros |
| An adapter for each outside signal that is not an HTTP call: a queue message, a file that arrives, a change in a database | Trigger | A workflow runs on a timer only to see if something arrived. Or an operator continues a run each time a message arrives |
| A producer for a standalone Event trigger, owned by the application, with its own authorisation | Trigger | An event that starts work comes from a source that nobody can pause, inspect or retry |
| A stable identifier on each delivery | Trigger | The host takes a signal twice when the sender sends it twice |
| A "get state" operation on each connector activity that starts work in another system, and a way to get an answer again | Connector activity | A deadline path cannot know if the answer came before the wait started. See [Call another system](call-a-system.md) |

### Act when something takes too long

Guide: [Wait with a deadline](../best-practices/wait-with-a-deadline.md)

| Building block | Kind | You need it when |
|---|---|---|
| Operations that refuse a change that comes too late, with an outcome such as "Already paid" or "Offer cancelled" | Connector activity | One step cancels an offer and another activates it in the same minute. Or a late payment gets lost or activates the policy |
| An "escalate" activity that informs the responsible person of a team, with the case, the step and the reason | Activity | A script writes the escalation mail. Or a manager must search the group queue to find an overdue task |
| Connector activities that set their own timeout from the connection and report "no answer in time" in one agreed way | Connector activity | Many workflows set their own seconds for each call. See [Call another system](call-a-system.md) |
| A "get state" operation for every operation that starts work elsewhere | Connector activity | A deadline path cannot know if the other system did the work after all |
| An undo for every operation that the "too late" path must cancel | Undo activity | The "too late" path ends in a step called "notify operations". See [Stay consistent across systems](../best-practices/stay-consistent.md) |
| The agreed periods as named settings, also the periods in working days | Setting | The same period is a literal in many workflows, and some workflows change it |

### Do work in parallel

Guide: [Choose the order and parallel work](../best-practices/order-and-parallel-work.md)

| Building block | Kind | You need it when |
|---|---|---|
| Connector activities that are safe to run next to each other: no shared data, one result for each call | Connector activity | Two paths that call the same system get each other's results |
| Connector activities that run their call in the background, so that a slow call does not delay the other paths | Connector activity | The diagram has parallel paths, but the calls still take the sum of their durations |
| Activities that return their result and do not write workflow variables themselves | Activity | A script after the join repairs a variable that two paths wrote, or the validation cannot see a write |
| A limit for each connection on calls at the same time, where the other system needs one | Host setting | Parallel paths and parallel runs overload another system |
| One activity that updates a counter or a balance in the system that owns it | Connector activity | Several paths update a shared total in a workflow variable |

### Keep a process alive for days or months

Guide: [Carry the right data](../best-practices/carry-the-right-data.md)

| Building block | Kind | You need it when |
|---|---|---|
| Activities that stay compatible within a major version: no removed input, no changed meaning | Activity | After a release, old runs fault with "unknown input" or "unknown activity". See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md) |
| Activities that pass the [operation key](../glossary.md#operation-key) to the other system on every write | Connector activity | After a crash, the step sends a letter twice. See [Stay consistent across systems](../best-practices/stay-consistent.md) |
| A host default for the persistence mode that fits the organisation | Host setting | Workflows whose workflow engineer chose nothing get a mode that does not fit them |
| A view or report of open runs by age and by step | Report | Nobody can say how many runs are open, or how old the oldest is |
| A store for large content, with activities that take and return references | Connector activity | The data of a run grows with every step. See [Keep large and sensitive values safe](payloads.md) |
