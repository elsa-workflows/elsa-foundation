# Building capabilities

This page is for the platform team: the people who build the building blocks that workflow engineers use. Today that work is done in .NET. [Extending the toolbox](../best-practices/extending-the-toolbox.md) explains the same building blocks from the workflow engineer's side: what they are, when you need one and how to ask for it. This page says how to build them well, and what each page of the [best-practices guide](../best-practices/README.md) asks for.

## What you can build

| Kind | Use it for | How |
|---|---|---|
| Activity | One technical capability with typed inputs, a typed result and declared outcomes | A class based on `Activity<TResult>`, with `[Activity]`, `[ActivityInput]` and `[Version]`. Activities in a loaded assembly are discovered and appear in the toolbox |
| Connector activity | An activity that calls another system | The connector template (`dotnet new elsa-connector`), based on `ConnectorActivity<TResult>`. It declares its connection with `[ActivityConnection]` and applies it with `ApplyConnectionAsync` before it sends. The test project uses `ConnectorHarness` with in-memory connections and secrets |
| Connection | The address and credentials of a system, by name | A named connection in the host, of the right type, with its credentials in a secret store |
| Host function | A named value or a small pure function for expressions, such as a setting | A host function declaration under a namespace prefix. It takes and returns plain data |
| Script library | Shared functions that workflow engineers call from expressions | A file of functions registered under a namespace in the host's settings |
| Pick list | A fixed set of valid values on an input, such as product codes or connection names | Options on the activity input, or an options provider when the list comes from data |
| Decision activity | A decision that a decision table cannot hold | An activity whose outcomes are the business answers |
| Undo activity | The reverse of an activity that writes | A second activity, designed together with the first |
| Permission | A business permission that an endpoint, a user task or a role refers to | Registered with the host; roles hold permissions |

## Rules for every activity you build

1. **Name it after what the business gets.** For example, "Get policy", not "Run query".
2. **Take business values as inputs.** No address, no credential, no name of a system. Put the common inputs in the `Essential` tier and the rest in `Optional` or `Setting`.
3. **Declare the answers the business acts on as outcomes.** Translate codes into names inside the activity.
4. **Report a failure as a fault** with a stable code, a category and a clear message. Do not return a success flag.
5. **Return a typed result** with the fields the process uses. Where the answer comes from a configurable source, such as a rule set or a service with versions, include the name and version of what answered, so that it can be recorded.
6. **Make a repeat harmless.** Use the operation key the engine gives the activity, so that a step that runs again after a crash does not write twice. Say "safe to repeat" in the activity's description, because the canvas does not show it.
7. **Keep its contract stable.** A published workflow uses the newest installed version of the activity with the same major number. Within a major version: no removed or renamed input, output or outcome, no new outcome and no changed meaning. A breaking change gets a new major version, and the old major stays installed while workflows and their runs use it. See [Keep the contracts a workflow depends on stable](../best-practices/keep-contracts-stable.md).
8. **Ship tests with it.** A workflow engineer cannot debug your activity.

## What the default host does not run yet

The default host refuses to publish a workflow with an installed activity that waits. An installed activity that runs in the background, or that has a connection or credential input, runs. An installed activity with child activities runs when it derives from `CompositeActivity` and is registered with `AddActivity`. The pages of the best-practices guide describe such activities as designed and mark the capability *Not yet run by the default host*.

## What each page asks of you

The tables below are taken from the "Building blocks" section of every page. Each links to the page that explains why.

## Before you draw

### [Scope a process before you draw it](../best-practices/scope-a-process.md)

| Building block | Kind | You need it when |
|---|---|---|
| The triggers the start events need, with standalone triggers in the host | Trigger | The process starts with steps that fetch what the trigger should have delivered |
| Services for queries and calculations that hold no procedure | Service | Many workflows return data and have no decision and no wait |
| Activities for the technical steps the main path uses | Activity | The first diagram cannot be the main path alone, because technical steps fill it |
| User task forms that show a proposal and take a correction | Activity | Every case goes to a person because there is no way to show a proposal |
| A controlled owner tag, such as an owning team, with the agreed owners as its values | Pick list | Nobody can list the workflows of one owner |
| Figures per step: how often a person changed the proposal, and why | Report | The owner cannot decide what to automate next |

### [Draw a diagram people can read](../best-practices/readable-diagram.md)

| Building block | Kind | You need it when |
|---|---|---|
| Activities with a business display name and a short description | Activity | Boxes carry the name of their activity type, with or without a number |
| Activities that return a result in the shape the next step needs, and connector activities that do their own lookup, token and mapping | Connector activity | The same three boxes stand in front of every call to a system, or more than one box in ten sets a variable or runs a script |
| Activities with declared outcomes that carry business names | Activity | Branches are named after status codes because the activity returns a code |
| A check that runs the diagram checks of step 10 over the exported definitions, in the delivery pipeline | Check in the pipeline | Diagrams grow past the limit and nobody notices until a review |
| A short list of agreed terms and step names for the domain, kept with the process's folder | Agreement | The same step has three different names in three diagrams |

## Entering and leaving

### [Offer a process over HTTP](../best-practices/expose-http-api.md)

| Building block | Kind | You need it when |
|---|---|---|
| A validation activity for requests | Activity | A request is checked in scripts, or "not valid" has more than one shape of findings. See [Validate input and report errors](../best-practices/validate-input.md) |
| One answer shape: an activity or a shared function that builds the standard body and headers | Activity | Every response carries the same script that builds headers, or two shapes of error body are in use |
| Business permissions for endpoints | Permission | A policy name is copied from another endpoint. See [Control who may start, act, see and change](../best-practices/control-access.md) |
| Authentication of callers on the host, before the endpoint is reached | Host setting | Endpoint workflows start with steps that read the caller from a token |
| The base path of the HTTP routes | Host setting | Routes of one API start with different paths |
| The HTTP reply deadline (30 seconds unless changed) | Host setting | Callers that wait get 408, or nobody knows how long "answer when done" may take |
| The largest request body (1 MiB unless changed) | Host setting | Callers get 413 for requests the business expects |
| Standalone triggers in the host | Trigger | A diagram starts with two triggers that join, or the same process exists once for the schedule and once for the request |
| A plain API next to the engine for questions that hold no process | Service | Endpoint workflows read data and return it, with no decision and no write |

### [Validate input and report errors](../best-practices/validate-input.md)

| Building block | Kind | You need it when |
|---|---|---|
| A validation activity, such as "Validate application" or one general "Validate against schema", with the outcomes Valid and Invalid and a typed list of findings | Activity | A validation takes several steps (fetch the schema, handle "schema not found", validate), or a long script checks fields one by one |
| Schema names offered as a list on the validation activity | Pick list | A schema is pasted into an activity input or a variable default |
| A schema store that keeps schemas by name and version, readable by the documentation of your API as well | Host setting | Schemas are copied between workflows, or the API documentation and the validation disagree |
| A rule set input on the validation activity, or a decision table, for rules across fields | Decision activity | A hand-written script checks rules that a schema cannot express |
| The standard "not valid" answer, so every 400 body has one shape | Activity | A script maps validation errors to the error body, and that script is copied |

### [Report the result to whoever started the process](../best-practices/notify-the-caller.md)

| Building block | Kind | You need it when |
|---|---|---|
| A call-back activity per kind of caller, named after the business act, such as "Report result to intermediary", with the outcomes "Delivered" and "Not delivered", and "Refused" when the recipient can refuse a report | Connector activity | The report is built in the workflow from a mapping, a token step and an HTTP call |
| A named connection per recipient or per kind of recipient | Connection | A script selects the recipient's address or message format |
| Repeated attempts for short failures inside the call-back activity, before it ends with "Not delivered" | Connector activity | A single failed call ends the report, or retries are drawn in the workflow |
| The [operation key](../glossary.md#operation-key) sent with the report, so the recipient can drop a second copy | Connector activity | A recipient gets the same result twice and acts on it twice |
| A delivery record per attempt: recipient, reference, time and the recipient's answer | Report | Nobody can say whether a given caller was told a given result |
| The reference, the result messages and what a repeat looks like, agreed with each caller | Agreement | A caller cannot match a result to its request |

## Access

### [Control who may start, act, see and change](../best-practices/control-access.md)

| Building block | Kind | You need it when |
|---|---|---|
| The business permissions from the matrix, registered with the host | Permission | A workflow engineer asks which policy name to type, and the answer is "copy it from that other endpoint" |
| Roles that match the business roles, each holding its permissions | Permission | A role exists that matches no row of any matrix, or granting access needs a code change |
| The mapping from the identity provider to roles: claim mapping for callers that present a token, provisioning for people who sign in | Host setting | Group or scope names of the identity provider appear in workflows or policy names |
| A named policy in host code, only where a permission is not enough, such as a required client certificate | Permission | An endpoint needs a condition that no permission expresses |
| Authentication of callers on the host, before the endpoint is reached | Host setting | Workflows read the caller from a token |
| The list of public endpoints, each with its reason, kept with the pipeline checks | Agreement | Nobody can say whether an open endpoint is open on purpose |
| A pipeline check that refuses an endpoint with Authorize on and no Policy, with a Policy and Authorize off, with Authorize off and not on the public list, or with a Policy that is not registered | Check in the pipeline | A wrong setting is found only when a reviewer happens to see it |
| Separate tenants where two parties must not see each other's workflows, runs or connections | Host setting | A customer's name appears in a policy name |
| A published copy of what is in force: permissions, roles, who holds what | Report | Nobody on the business side has seen the list of permissions |

### [Use the caller's identity in the process](../best-practices/caller-identity.md)

| Building block | Kind | You need it when |
|---|---|---|
| One mapping from claim to caller fact, for example "calling party" from the claim that holds the party's identifier | Host setting | A workflow input is called token, claims, user or headers, or a workflow engineer asks how to read a claim |
| An entry point that authenticates the caller and passes the caller facts to the workflow as its declared inputs. The caller cannot set the facts itself | Trigger | Several workflows start with the same steps that find out which partner is calling, or a workflow trusts a field in the request that states the caller's own identity |
| A look-up of the calling party in a registry of parties, with what differs per party: the kind of party, how to report, which products | Activity | Per-party settings are looked up in scripts, or a condition contains a partner's name |
| One connection per system the process calls, with rights that fit what the process does | Connection | A token is stored in a variable or forwarded to another system |
| For a system that must know the end user: an activity that takes the calling party as a business input | Connector activity | The caller's credentials are passed to another system |

## Working with other systems

### [Call another system](../best-practices/call-a-system.md)

| Building block | Kind | You need it when |
|---|---|---|
| "Get policy" and one activity for each business operation on a system | Connector activity | The same Send HTTP Request, with the same settings, is in more than one workflow. Or a request needs more than an address and a body |
| An activity that replaces a reusable activity with only one request | Connector activity | A reusable activity has a fixed technical input and output, no business decision and many callers. All callers give it the same constant, such as the name of the system |
| Outcomes with the names of the business answers, and a fault when the system is not available or gives an answer outside its contract | Connector activity | A caller reads the content of the result to know if the request was successful |
| A named connection for each system, in each environment | Connection | Without it, a person types an address, a token or a key into a step, a header or a variable. Or a script makes an address or reads credentials |
| Credentials in the secret store, with a reference from the connection | Host setting | A definition or a run contains a credential |

### [Map data between shapes](../best-practices/transform-data.md)

| Building block | Kind | You need it when |
|---|---|---|
| A mapping activity: the source message and the mapping name in, a typed message out. Mappings are kept by name and version | Activity | A mapping of many lines is written inside an activity input, or a mapping script is fetched from a store and run in place |
| The mapping names as a pick list on the mapping activity | Pick list | A mapping name is typed into a step |
| Registered types for the messages that workflows exchange | Host setting | Most variables have a free-form type |
| A script library with the shared functions | Script library | The same function body appears in more than one script |
| Host functions for what a script cannot do itself, such as a look-up in reference data | Host function | A script needs data that only the host can reach |
| Activities that return the right shape | Activity | Steps named "Fix …", "Convert …" or "Temp …" follow a call or a mapping |

### [Start work in another domain and learn the result](../best-practices/hand-off-between-domains.md)

| Building block | Kind | You need it when |
|---|---|---|
| A connector activity per operation of a domain that runs elsewhere, named after the request: "Register party" | Connector activity | A workflow builds another domain's query or message by hand, or one generic "call other domain" step is used for every request with the request kind as an input |
| A named connection to that domain | Connection | A workflow selects a connection or a path with a string to reach another domain |
| Named types for the request and the result of each hand-off | Activity | Two domains each hold a copy of the other's message format |
| An event source for results that arrive from outside the host | Trigger | A caller polls another domain to find out whether its request is done |
| A published list of hand-offs per domain: request, inputs, outputs, answers, event names | Agreement | A workflow engineer of another domain must open the workflows to find out how to use them |

## Deciding

### [Make a business decision](../best-practices/decide.md)

| Building block | Kind | You need it when |
|---|---|---|
| Decisions enabled in the host | Host setting | Rules live in scripts or settings, or a rule is changed by editing a workflow |
| Access to the decision tables for the domain experts who own them | Permission | A domain expert asks the workflow engineer what the rule is |
| A decision activity per decision that a table cannot hold, with the answers as declared outcomes | Decision activity | An activity returns a numeric status, and every workflow that uses it has the same Switch on the same numbers |
| The reasons and the rule set version in the result of a decision activity | Decision activity | A service decides and the workflow receives only yes or no |
| Activities whose typed results hold the facts that decisions need | Activity | A script or a mapping produces a flag, and a decision in the diagram reads only that flag |
| Import of existing tables in DMN | Host setting | The business already keeps its rules as DMN tables |

### [Vary behaviour per product or party](../best-practices/vary-per-product.md)

| Building block | Kind | You need it when |
|---|---|---|
| The product list as a pick list on every activity input that takes a product | Pick list | A product name is typed into a condition or an input |
| One source for that list, shared with the product table and with other systems | Agreement | A product is spelled in different ways in different places, or a script maps a product name to a key |
| Activities whose per-product behaviour is an input, with the allowed values as a pick list | Activity | A Switch around a step chooses how that step is done |
| Access to the product table for its owners | Permission | Adding a product needs the platform team |
| The published workflows offered as a list when a row of the product table is made | Pick list | A workflow id in the product table is typed by hand |
| A check that every workflow id in the product table is published in every environment that uses the table | Check in the pipeline | A product table holds workflow ids for a computed Dispatch Workflow target |

## Structure

### [Build a process from sub-processes](../best-practices/compose.md)

| Building block | Kind | You need it when |
|---|---|---|
| An activity for every technical step the sub-processes need: a call, a mapping, a lookup | Activity | A reusable activity has a technical name, a fixed technical input and output, no business decision and many callers |
| A setting for a value that every caller passes the same way | Setting | Callers pass the same constant into a reusable activity every time |
| Named types for the values that cross a boundary | Activity | Inputs and outputs are typed as "object" because no named type exists |
| Reusable activities enabled in the host, for authoring and for running | Host setting | Workflow engineers cannot build, publish or upgrade sub-processes |
| A list of which published workflows use which version of each reusable activity | Report | Nobody knows which callers run which version of a sub-process |

### [Keep process context through the steps](../best-practices/carry-context.md)

| Building block | Kind | You need it when |
|---|---|---|
| Named types for the business facts, such as a policy number, money and a period | Activity | Variables are typed "object" because the right type is not offered |
| Activities that take business values as inputs and never a "context" | Activity | An activity has one input called "context", "data" or "request" |
| A start request through the API that carries the caller's reference as the correlation id | Agreement | A script at the start of every workflow builds the correlation id |

### [Use configuration, constants and feature flags](../best-practices/configuration.md)

| Building block | Kind | You need it when |
|---|---|---|
| A named settings function per group of settings. It returns the one value asked for, as JSON, and never a secret | Host function | A script reads a whole settings object to use one field of it, or the same lines that find an entry by key appear in many scripts |
| Named settings, such as the quote validity in days | Setting | A constant that the business may change is typed into a step or held in a variable default |
| Small helper functions, where a setting needs a calculation around it | Script library | The same calculation around a setting appears in several scripts |
| Pick lists on activity inputs, fixed or from data, for product codes, schema names, mapping names, tenants and parties | Pick list | A variable default holds a schema key, a product code, a tenant id or a party id, or the same code is typed in several workflows |
| A named connection for every system | Connection | A variable default holds an address or a connector key |
| A decision table or a decision activity for each feature flag that changes the process | Decision activity | A flag is read in a script or in a condition |
| A published list of the setting names and what each means | Report | A workflow engineer cannot find a setting without reading code |

### [Handle large or sensitive values](../best-practices/payloads.md)

| Building block | Kind | You need it when |
|---|---|---|
| Store activities: "Store document" returns a reference, "Get document" and "Delete document" take one | Activity | A workflow calls a store with Send HTTP Request, or the same document is saved at several points "to be sure" |
| Activities that fetch, use and drop, such as "Add documents to claim file", which takes references and returns a status | Activity | Variables hold whole messages that only one later step reads |
| A connection for each system that needs a key | Connection | A variable is named after a token, a key or a connection description, or a script builds a header from a credential |
| Credential inputs on activities that need a key and have no connection | Activity | A key is typed into an input or read from a variable |
| Sensitive inputs on activities that take personal data | Activity | A bank account number is visible in the inputs of a step |
| A mark on every input that an activity copies into its result, its own state or a fault | Activity | A secret bound to such an input can be read in a run |
| A secret store, with rotation | Host setting | A secret is in a definition, an export or a run |
| Retention, deletion and access rights for the document store | Agreement | Nobody knows how long a stored document is kept or who deletes it |
| The host limits for request and answer size | Host setting | A request with a large file is refused and nobody knows which limit applied |

## When things go wrong

### [Tell failure from rejection](../best-practices/fail-and-reject.md)

| Building block | Kind | You need it when |
|---|---|---|
| Activities that declare their business outcomes | Activity | A decision after a step tests a success flag or a status code that the activity returned |
| Activities that fault with a stable code, a category and a clear message | Activity | Incidents cannot be triaged, or the same failure has different codes in different places |
| A short published list of fault codes and categories | Agreement | Reusable activities use codes and categories that nobody else recognises |
| An undo activity for each activity that writes to another system | Undo activity | A write must be undone when a later step fails, and the undo is drawn by hand |
| A custom incident strategy, when the two built-in ones do not fit | Host setting | Certain fault categories must go to another team |
| A scope activity for a duty that must be fulfilled however the work inside it ends | Activity | A reservation must be released on every way out; see [Protect an entity from concurrent change](../best-practices/protect-an-entity.md) |

### [Undo partial work](../best-practices/undo-partial-work.md)

| Building block | Kind | You need it when |
|---|---|---|
| An undo activity for every activity that writes to another system | Undo activity | A write activity exists without an undo activity, or a failure message asks for manual intervention |
| Writes and undos that use the operation key the engine gives them | Activity | A repeat after a crash or a retry writes twice |
| An undo that works whether or not the write happened | Undo activity | An undo activity fails when there is nothing to undo |
| A fault with the category `outcome-unknown` when a call timed out and the activity cannot tell whether the write happened | Activity | A write with an uncertain result is treated as not done, and is left in place |
| A result on the write activity that carries what the undo needs | Activity | The undo cannot be bound to the result of its step |
| The other system applies a write at most once per operation key, undoes it for that key, and refuses a late write whose undo has already arrived | Agreement | A scope is relied on for a system whose owner has not agreed to this |

### [Protect an entity from concurrent change](../best-practices/protect-an-entity.md)

| Building block | Kind | You need it when |
|---|---|---|
| Write activities that refuse an outdated write and report it as an outcome | Activity | A process reserves an entity only to avoid overwriting a change |
| **Reserve** with the outcomes Reserved and In use | Activity | A conflict surfaces as a failure with an incident, and someone closes these incidents every day |
| An expiry on Reserve with a sensible default and an upper limit | Activity | A workflow passes an expiry far in the future because the activity demands one and no default exists |
| **Release** that succeeds when the reservation is already gone or expired | Undo activity | Releasing twice, or after expiry, faults |
| A reservation result that Release takes as input | Activity | A token is copied through variables to reach Release |
| **Hold reservation**: takes the reservation, returns it, and does nothing else | Activity | A compensation scope has no first step to carry Release as its undo |
| One scope activity that reserves, runs the activities placed inside it, and releases however they end | Activity | The reserve-and-release pattern is used in several processes, or Release is drawn in several places in one process |
| The owning system holds the reservation, with a maximum expiry | Agreement | Entities stay blocked until someone clears them by hand |

### [Survive a repeated request](../best-practices/repeat-safely.md)

| Building block | Kind | You need it when |
|---|---|---|
| Write activities that send the operation key of the step to the other system, and say "safe to repeat" in their description | Activity | A run fails with "already exists" from another system, or a write activity sends no key the other system can recognise |
| A registration activity per kind of business request, with the outcomes Registered and Already registered | Activity | Two runs exist for one business request, or a script searches earlier records to find out whether a request is new |
| An "imported before?" check that reads the system of record | Activity | An import stops at the first file it has seen before |
| A rule for each caller: it sends a request key with a start and repeats it on a retry | Agreement | A workflow makes its own identifier for a request at the start, or a caller is told to wait and not retry |
| The agreement with the owner of each system that it accepts and remembers the operation key | Agreement | A write activity sends a key, but nobody knows whether the other system checks it |

## Volume and people

### [Run a job over many items](../best-practices/process-many-items.md)

| Building block | Kind | You need it when |
|---|---|---|
| A selecting activity per source, which returns a batch of at most 1,000 item keys and the outcome "No more items" | Activity | A script in the job workflow advances a page number or a cursor |
| A selection that marks the items it hands out, or that selects by a state the per-item workflow changes | Activity | A second run picks up the same items as the first |
| "Open job run" with the outcomes Opened and Already running, and a job run record behind it | Activity | Two runs of one job overlap, or a job relies on a setting that allows one run at a time |
| "Record item result", which stores the result with the job reference | Activity | The job workflow pushes results into a list variable after every item |
| "Summarise job run", which returns the totals for a job reference | Activity | The only report of a job is "started" |
| Standalone triggers in the host, with permissions for who may manage, enable and pause them | Host setting | A script reads a schedule or an "enabled" flag from configuration, or a schedule lies far in the future to mean "off" |

### [Hand a case to a person and continue](../best-practices/people-in-the-process.md)

| Building block | Kind | You need it when |
|---|---|---|
| User tasks in the host, with the inbox and the form editor | Host setting | A workflow creates a ticket in another system through a call and then ends |
| Permissions to read, act on and manage tasks, held by the roles of the business | Permission | People cannot see the tasks they must decide, or can act on tasks of another team |
| Groups that match the teams of the business | Host setting | A task is assigned to a named person because there is no group for the team |
| The four-eyes rule: a task access rule that refuses the person who decided the related task, or a check activity with the outcome "Same person" | Permission | A script compares two user ids, or a four-eyes check can be switched off |
| Forms, or a form provider for an existing form system | Host setting | A person types a reason or an amount in a free text field without checks |
| Activities that fetch what a task refers to | Activity | The whole case, with all documents, is copied into the task |
| A task screen in the business application, through the task API | Agreement | Staff do not work in Studio and decide in another application |

## Keeping track

### [Leave a business audit trail](../best-practices/audit-trail.md)

| Building block | Kind | You need it when |
|---|---|---|
| A recording activity for the system of record, named after the business event or with the event as an input | Activity | A business event must be shown later, or a script builds a "history" object and sends it at the end |
| The recording activity uses the [operation key](../glossary.md#operation-key) | Activity | Always: a repeated step must not record the event twice |
| Results that name what answered and its version, for calls to services and rule engines | Activity | The workflow cannot tell which version of a service or rule set answered |
| A decision activity that returns the rule set, its version and the reasons, when another system makes the decision | Decision activity | A service decides and the workflow receives only yes or no |
| Host logging routed by category, with the workflow instance id on every entry | Host setting | Log entries of processes do not reach the place where operations looks |
| How long run history is kept, and which values are stored | Host setting | The technical history keeps personal data longer than allowed, or is gone before support needs it |
| A link from a business record to the run, such as the run id or correlation id stored with the record | Activity | A question about a case cannot be traced to the technical history |

### [Measure the process](../best-practices/measure-the-process.md)

| Building block | Kind | You need it when |
|---|---|---|
| Dashboards in the host, with the workflow questions and the permission for owners to read them | Host setting | Someone opens runs one by one to work out an average |
| A recording activity that stores the business result, its reason, the milestone times and the correlation id | Activity | A workflow builds counters or timestamps in variables and sends them somewhere at the end |
| A dataset for the dashboards over those business records, with result, reason and product as fields | Report | The owner's report is made from log lines, or rejections are counted by searching for a word in a message |
| Figures per milestone over many runs: an export of the run history to the reporting store, or times written by the recording activity | Report | Every team has its own spreadsheet with its own definition of cycle time |
| Retention of runs and of telemetry that matches the period the owner reports on | Host setting | Figures change when old runs are removed |
| The telemetry of the host sent to the built-in receiver or to the organisation's own monitoring, with the logging routed by category | Host setting | Technical speed and load cannot be watched apart from business measures |
| Fixed lists for reasons, as outcomes or as values of a decision table | Pick list | Rejection reasons are free text |

### [Test a workflow and stand in for its surroundings](../best-practices/test-and-mock.md)

| Building block | Kind | You need it when |
|---|---|---|
| The same connection names in every environment, each with its own address and credentials | Connection | A workflow is changed when it moves between environments, or a connector key in configuration points to a mock |
| A stand-in service for each system that has no test instance, reached through the test connection | Connection | A mock of a system is built as a workflow with an endpoint |
| Stand-ins whose answer is chosen by the test data, including a rejection, a slow answer and a failure | Connection | A rejection or failure path can only be reached by changing the workflow |
| A test environment that Studio connects to | Host setting | Workflow engineers test by publishing to production and watching |
| Tests for every connector activity, run without a live system | Check in the pipeline | A connector activity's mapping or failure behaviour is only seen in a workflow run |
| A release step that selects what goes to production | Check in the pipeline | A workflow with "Mock" or "Test" in its name is published in production |
| A scenario runner that starts each scenario, delivers what the run waits for, and compares the run with the expectation | Check in the pipeline | A change is tested by one person who runs the main path once |
| A coverage report: the steps and outcomes of the published workflow that are in no scenario's run | Report | A rejection path fails in production and nobody can say when it last worked |
| Deadline periods as named settings, with short values in the test environment | Setting | A deadline scenario waits for the real period |

## Running and changing

### [Keep the contracts a workflow depends on stable](../best-practices/keep-contracts-stable.md)

| Building block | Kind | You need it when |
|---|---|---|
| Activities whose contract stays compatible within a major version | Activity | A deployment of an activity breaks workflows that were not changed |
| The old major version of an activity kept installed while workflows and runs use it | Host setting | A run started months ago faults because its activity version is gone |
| A list of which published workflows use which setting, script function, connection and event | Report | Nobody can say what a change to a setting or a library will reach |
| Named settings, read through a host function, instead of values typed into steps | Setting | A value that may change is typed into several workflows |
| A review of changes to settings, script libraries, connections and events in the delivery pipeline | Check in the pipeline | A change to a shared part reaches production without review |
| Agreed contracts with other systems: fields, answers, versions | Agreement | A change in another system breaks a workflow without warning |

### [Change a process that has runs in flight](../best-practices/change-a-running-process.md)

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
| Separate rights for changing and for publishing, for workflows and for decision tables | Permission | A change is published by the person who made it, without a decision. See [Control who may start, act, see and change](../best-practices/control-access.md) |

### [Operate and recover runs](../best-practices/operate-and-recover.md)

| Building block | Kind | You need it when |
|---|---|---|
| Retry with back-off inside every connector activity, for failures that can pass: a time-out, a refused connection, a "try again later" answer | Connector activity | A loop with a counter and a Delay is drawn around a call, or nobody can say how many times a call is tried |
| The number of attempts, the waiting time and the time-out per connection or per system | Host setting | A time-out is found in production because nobody set one, or changing a retry needs a new version of a workflow |
| A fault with a stable code, a category and "can be retried", raised only when the attempts are used up | Connector activity | Every incident has the same code and a technical message |
| Operation keys passed to the receiving system on every write | Connector activity | An operator retries a run and the customer gets two letters |
| An alert when a run faults, an incident stays open or a run is parked | Report | Operations hears about a faulted run from the customer, or faulted runs are weeks old |
| A runbook per fault code: what it means, who repairs it, whether to retry | Agreement | Recovery depends on one person |
| An incident strategy for fault categories that need other handling than stop or continue | Host setting | Neither Fault nor Continue with incidents fits a category of failure |
| The reply deadline of HTTP endpoints, and how long finished, cancelled and faulted runs are kept | Host setting | Callers wait too long for an answer, or old runs are removed by hand |
| Roles that give operations `workflows/runtime:manage` without the right to change or publish workflows | Permission | The people who recover runs can also change the process |

## Waiting, time and parallel work

### [Wait for something outside the workflow](../best-practices/wait-for-an-event.md)

| Building block | Kind | You need it when |
|---|---|---|
| A published list of events: the name, which business key is the correlation id, and the fields of the payload | Agreement | Event names contain a policy number, or the waiting workflow cannot tell which fields the payload has |
| One agreed way to write each business key | Agreement | Two workflows write the same key in different ways, for example with and without leading zeros |
| An adapter for every outside signal that is not an HTTP call: a queue message, a file that arrives, a change in a database | Trigger | A workflow runs on a timer only to look whether something arrived, or an operator resumes a run each time a message comes in |
| A producer for a standalone Event trigger, owned by the application, with its own authorisation | Trigger | An event that starts work comes from a source nobody can pause, inspect or retry |
| A stable identifier on every delivery | Trigger | A signal that is sent twice is taken twice |
| A "get state" operation on every connector activity that starts work elsewhere, and a way to have an answer sent again | Connector activity | A deadline path cannot find out whether the answer was sent before the wait started. See [Call another system](../best-practices/call-a-system.md) |

### [Act when something takes too long](../best-practices/deadlines.md)

| Building block | Kind | You need it when |
|---|---|---|
| Operations that refuse a change that comes too late, with an outcome such as "Already paid" or "Offer cancelled" | Connector activity | An offer is cancelled and activated in the same minute, or a late payment is lost or activates the policy |
| An "escalate" activity that informs the responsible person of a team, with the case, the step and the reason | Activity | An escalation is a mail composed in a script, or a manager finds an overdue task by scrolling through the group queue |
| Connector activities that set their own timeout from the connection and report "no answer in time" in one agreed way | Connector activity | Seconds are tuned per call in many workflows. See [Call another system](../best-practices/call-a-system.md) |
| A "get state" operation for every operation that starts work elsewhere | Connector activity | A deadline path cannot find out whether the other system did the work after all |
| An undo for every operation the "too late" path must take back | Undo activity | The "too late" path ends in a step called "notify operations". See [Undo partial work](../best-practices/undo-partial-work.md) |
| The agreed periods as named settings, including periods in working days | Setting | The same period appears as a literal in many workflows and is changed in some of them |

### [Do work in parallel](../best-practices/parallel-work.md)

| Building block | Kind | You need it when |
|---|---|---|
| Connector activities that are safe to run next to each other: no shared state, one result per call | Connector activity | Two branches that call the same system get each other's results |
| Connector activities that run their call in the background, so that a slow call does not hold up the other branches | Connector activity | Parallel branches are drawn and the calls still take the sum of their durations |
| Activities that return their result and do not write workflow variables themselves | Activity | A script after the join repairs a variable that two branches wrote, or the validation cannot see a write |
| A limit per connection on calls at the same time, where the other system needs one | Host setting | Parallel branches and parallel runs overload another system |
| One activity that updates a counter or a balance in the system that owns it | Connector activity | Several branches update a shared total in a workflow variable |

### [Keep a process alive for days or months](../best-practices/long-running-process.md)

| Building block | Kind | You need it when |
|---|---|---|
| Activities that stay compatible within a major version: no removed input, no changed meaning | Activity | Old runs fault after a release with "unknown input" or "unknown activity". See [Keep the contracts a workflow depends on stable](../best-practices/keep-contracts-stable.md) |
| Activities that pass the [operation key](../glossary.md#operation-key) to the other system on every write | Connector activity | A letter is sent twice after a crash. See [Survive a repeated request](../best-practices/repeat-safely.md) |
| A host default for the persistence mode that fits the organisation | Host setting | Workflows whose workflow engineer chose nothing get a mode that does not fit them |
| A view or report of open runs by age and by step | Report | Nobody can say how many runs are open, or how old the oldest is |
| A store for large content, with activities that take and return references | Connector activity | A run's state grows with every step. See [Handle large or sensitive values](../best-practices/payloads.md) |
