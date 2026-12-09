# Providing capabilities

This page is for the .NET engineers who support process engineers. Process engineers draw the business procedure. They can only do that when the technical capabilities they need are in the toolbox. This page says how to recognise that one is missing, what kinds of component you can provide, and what each page of this guide asks of you.

## When a capability is missing

Process engineers rarely ask for an activity. They build what they need from what they have. Look at their workflows for these signs:

- **A reusable activity with a technical name and no business decision in it.** It has a fixed input and output, many callers, and callers pass it the same constant every time. It is standing in for an activity.
- **The same script in several workflows.** It is standing in for a shared function.
- **A script that reads settings and takes them apart.** It is standing in for a named setting.
- **An address, a token or a password in a variable.** It is standing in for a connection.
- **A decision that reads a flag a script produced.** It is standing in for a decision table or a decision activity.
- **A block that is copied after every step.** It is standing in for something the engine or a scope should do once.

Review the workflows for these signs regularly. Each one you remove takes boxes out of every diagram that had it.

## What you can provide

| Component | Use it for | How |
|---|---|---|
| Activity | One technical capability with typed inputs, a typed result and declared outcomes | A class based on `Activity<TResult>`, with attributes for its inputs and outcomes. Activities in a loaded assembly are discovered and appear in the toolbox |
| Connector activity | An activity that calls another system | The connector template (`dotnet new elsa-connector`), based on `ConnectorActivity<TResult>`. It declares its connection and comes with a test harness |
| Connection | The address and credentials of a system, by name | A named connection in the host, with its credentials in a secret store |
| Host function | A named value or a small pure function for expressions, such as a setting | A host function declaration with a namespace prefix. It takes and returns plain data |
| Script library | Shared functions that process engineers call from expressions | A file of functions registered under a namespace in the host's settings |
| Pick list on an input | A fixed set of valid values, such as product codes or connection names | Options on the activity input, or an option provider when the list comes from data |
| Decision activity | A decision that a table cannot hold | An activity whose outcomes are the business answers |
| Undo activity | The reverse of an activity that writes | A second activity, designed together with the first |

## Rules for every activity you build

1. **Name it after what the business gets.** "Get policy", not "Run query".
2. **Take business values as inputs.** No address, no credential, no name of a system. Put the common inputs in the essential tier and the rest in the optional tiers.
3. **Declare the answers the business acts on as outcomes.** Translate codes into names inside the activity.
4. **Report a failure as a fault** with a stable code, a category and a clear message. Do not return a success flag and do not throw.
5. **Return a typed result** with the fields the process uses.
6. **Make a repeat harmless.** Use the operation key the engine gives the activity, so that a step that runs again after a crash does not write twice.
7. **Ship tests with it.** A process engineer cannot debug your activity.

## What each page asks of you

The tables below are taken from the pages of this guide. Each links to the page that explains why.

## Before you draw

### [Scope a process before you draw it](scope-a-process.md)

| What | Why |
|---|---|
| The triggers the start events need, with the standalone trigger features in the host | So the process starts at the business event and not at a technical one |
| Services for queries and calculations that hold no procedure | So these do not become workflows |
| Activities for the technical steps the main path uses | So the first diagram can be the main path and nothing else |
| The user task features, with forms that show a proposal and take a correction | So a step can be assisted before it is automatic |
| A controlled tag for the owner, such as an owning team, with the agreed values | So every workflow has an owner that can be filtered on |
| Figures per step: how often a person changed the proposal, and why | So the owner can decide what to automate next |

### [Draw a diagram people can read](readable-diagram.md)

| What | Why |
|---|---|
| Activities with a business display name and a short description | So a step reads well before the process engineer renames it |
| Activities that return a result in the shape the next step needs, and connector activities that do their own lookup, token and mapping | So no box is needed to prepare a call or to move a value |
| Activities with declared outcomes that carry business names | So branches are answers and not codes |
| A check that runs the rules of "Checks a tool can apply" over the exported definitions, in the delivery pipeline | So size, names and depth are tested on every change and not only in a review |
| A short list of agreed terms and step names for the domain | So the same thing has the same name in every diagram |

## Entering and leaving

### [Offer a process over HTTP](expose-http-api.md)

| What | Why |
|---|---|
| A validation activity for requests | So "not valid" is one step with one shape of findings. See [Validate input](validate-input.md) |
| A plain API for questions that hold no process | So lists, look-ups and documents are served without a run per question |
| The host's HTTP settings: the base path, the request deadline (30 seconds unless changed) and the largest body (1 MiB unless changed) | So "answer when done" has a known time limit and callers get the same limits everywhere |
| Authentication on the host, and the rules for who may call which route | A standalone HTTP trigger knows "authenticated" or "public". Finer rules belong to the host or the gateway in front of it |
| One answer shape: an activity or a shared function that builds the standard body and headers for an answer | So every endpoint reports findings and references the same way |
| The standalone trigger features in the host | So a workflow can have several ways in without a trigger in its diagram |

### [Validate input and report errors](validate-input.md)

| Aspect | What to provide |
|---|---|
| Name | What is validated: "Validate application", or one general "Validate against schema" |
| Inputs | The data, and the schema by name. Offer the schema names as a pick list |
| Outcomes | Declared on the activity: **Valid** and **Invalid** |
| Result | A typed list of findings: location, rule code, message |
| Failure | A fault with a stable code and category when the schema is not found or cannot be read |
| Schema store | Schemas kept by name and version, readable by the documentation of your API as well |
| Rule checks | When rules across fields are needed, a second input for the rule set, or a decision table. See [Make a business decision](decide.md) |

### [Report the result to whoever started the process](notify-the-caller.md)

| Aspect | What to provide |
|---|---|
| Name | The business act: "Report result to intermediary" |
| Inputs | The recipient as an identifier, the reference, the result. No address and no credentials |
| Connection | A named connection per recipient or per kind of recipient |
| Outcomes | "Delivered" and "Not delivered", and "Refused" when the recipient can refuse a report |
| Short failures | Repeated attempts inside the activity before it ends with "Not delivered" |
| Repeats | The operation key the engine gives the activity is sent with the report, so the recipient can drop a second copy |
| Delivery record | One record per attempt: recipient, reference, time and the recipient's answer, kept where operations and the business can read it |

## Access

### [Control who may start, act, see and change](control-access.md)

| What | Why |
|---|---|
| The list of business permissions from the matrix, registered with the host | So a policy name on an endpoint resolves, and so the list is one place |
| Roles that match the business roles, each holding its permissions | So granting access is a change of data |
| The mapping from the identity provider to roles: claim mapping rules for callers that present a token, provisioning for people who sign in | So group and scope names of the identity provider stay out of the workflows |
| A named policy in host code, only where a permission is not enough (for example a required client certificate) | So the exception is visible and rare |
| A host that authenticates callers before the endpoint is reached | The endpoint checks the caller the host has established |
| The mechanical checks in the pipeline, with the list of public endpoints | So a wrong setting does not depend on a reviewer seeing it |
| Separate tenants where two parties must not see each other's workflows, runs or connections | Permissions apply to a kind of resource within a tenant |
| A published copy of what is in force: permissions, roles, who holds what | So the business can compare it with the matrix |

### [Use the caller's identity in the process](caller-identity.md)

| What | Why |
|---|---|
| One mapping from claim to caller fact, for example "calling party" from the claim that holds the party's identifier | So the claim's name is in one place, and a change at the identity provider is one change |
| An entry point that authenticates the caller and passes the caller facts to the workflow as its declared inputs | The engine removes credential headers before a workflow sees a request, so the facts must be set by code that has seen the authenticated caller |
| The mapping from what the identity provider says about a caller to the business facts: which party, which role | So names from the identity provider never reach a workflow |
| A guarantee that the facts cannot be set by the caller | An intake that copies them from the request body has moved the problem, not solved it |
| A registry of calling parties with what differs per party: how to report, which products | So per-party behaviour is data |
| One connection per system the process calls, with rights that fit what the process does | The process acts as itself toward other systems |
| For a system that must know the end user: an activity that takes the calling party as a business input | So the user travels as data, not as a forwarded credential |

## Working with other systems

### [Call another system](call-a-system.md)

| Aspect | What to provide |
|---|---|
| Name | The business operation: "Get policy", "Calculate premium" |
| Inputs | Business values only, typed. Put the common ones in the Essential tier and rarely used ones in Optional or Setting |
| Connection | Declared on the activity, bound to a named connection of the right type |
| Result | A typed result with the fields the process uses |
| Outcomes | Declared on the activity, one per answer the business acts on |
| Failure | A fault with a stable code and category when the system cannot be reached or answers outside its contract |
| Tests | Unit tests with in-memory connections and secrets |

### [Map data between shapes](transform-data.md)

| What | Why |
|---|---|
| A mapping activity: the source message and the mapping name in, a typed message out | So a whole-message mapping is one step, and the mapping language is one choice for the whole setup |
| A place where mappings are kept by name and version, and a pick list of the names on the activity | So a mapping changes without a change to the diagram, and a run shows which mapping it used |
| Registered types for the messages that workflows exchange | So inputs, outputs and variables can name them and publication checks the bindings |
| A script library with the shared functions | So a format or calculation exists once and is called by name |
| Host functions for what a script cannot do itself | For example a look-up in reference data |
| Activities that return the right shape | So no step is needed to repair a result |

### [Start work in another domain and learn the result](hand-off-between-domains.md)

| What | Why |
|---|---|
| A connector activity per operation of a domain that runs elsewhere, named after the request: "Register party" | So the caller passes business values and never an address, a path or a query |
| A named connection to that domain | So credentials and addresses are not in the workflow |
| Named types for the request and the result of each hand-off | So both domains publish against the same contract and a mismatch is found at publication |
| An event source for results that arrive from outside the host | So an outside result resumes the waiting run as an event |
| A published list of hand-offs per domain: request, inputs, outputs, answers, event names | So a process engineer of another domain can use them without reading the workflows |

## Deciding

### [Make a business decision](decide.md)

| What | Why |
|---|---|
| The Decisions module enabled in the host, with access for the domain experts who own the tables | So rules are edited by the people who own them |
| Activities for decisions that a table cannot hold, with the answers as declared outcomes | So a calculation engine or rules service shows up in the diagram as a question with answers |
| For such an activity: the reason and the rule set version in its result | So the decision can be explained and reproduced |
| Typed inputs for the facts decisions need | So a table column can be bound without a script |
| Import of existing tables, where the business already has them in DMN | So rules are not retyped |

### [Vary behaviour per product or party](vary-per-product.md)

| What | Why |
|---|---|
| The product list as a pick list on every activity input that takes a product | So the identifier is chosen and never typed |
| One source for that list, shared with the product table and with other systems | So a product has one identifier everywhere |
| Activities whose per-product behaviour is an input, with the allowed values as a pick list | So "which calculation" is a choice in the step and not a branch around it |
| The Decisions module enabled, with access for the owners of the product table | So adding a product is a change by its owner |
| A check, in the release procedure, that every workflow id in the product table is published | Because a computed target is not checked at publication |

## Structure

### [Build a process from sub-processes](compose.md)

| What | Why |
|---|---|
| An activity for every technical step the sub-processes need | So no reusable activity is built to wrap a call, a mapping or a lookup |
| Named types for the values that cross a boundary | So inputs and outputs are typed and a mismatch is found when the workflow is published |
| The reusable activity features enabled in the host, for authoring and for running | So process engineers can build, publish and upgrade sub-processes |

### [Keep process context through the steps](carry-context.md)

| What | Why |
|---|---|
| Named types for the business facts: policy number, money, period | So variables, inputs and outputs are typed, and a mismatch is found when the workflow is published |
| Activities that take business values as inputs and never a "context" | So a step's needs are visible in the diagram |
| Where a process is started through the API: a start request that carries the caller's reference as the correlation id | So the run has its identity from the first step |

### [Use configuration, constants and feature flags](configuration.md)

| What | Why |
|---|---|
| A named settings function per group of settings, registered as a host function | So a workflow asks "quote validity in days" and gets a number. The function returns the one value asked for, as JSON, and never a secret |
| Small helper functions in a script library, where a setting needs a calculation around it | So the calculation exists once |
| Pick lists on activity inputs: a fixed list on the input, or an options provider for a list that comes from data | So product codes, schema names and mapping names are chosen and cannot be mistyped |
| Named connections for every system | So no address is a setting |
| A decision table or a decision activity for each feature flag that changes the process | So a flag is a visible question with named answers |
| A published list of the setting names and what each means | So process engineers find a setting without reading code |

### [Handle large or sensitive values](payloads.md)

| What | Why |
|---|---|
| Store activities: "Store document" returns a reference, "Get document" and "Delete document" take one | So a workflow passes references and the store is reached in one way |
| Activities that fetch, use and drop: "Add documents to claim file" takes references and returns a status | So bulky data never enters the run |
| Credential inputs on activities that need a key and have no connection | So the designer offers the secret picker and refuses a typed value |
| Sensitive inputs on activities that take personal data | So the value is masked in views and logs |
| A mark on every input that an activity copies into its result, its own state or a fault | So publication refuses a secret there |
| A secret store, with rotation | So no secret is in a definition, an export or a run |
| The store itself: retention, deletion and access rights | The engine commits the run; a document in a store is yours to keep consistent and to delete |
| The host limits for request and answer size | So the limits fit your messages and are the same everywhere |

## When things go wrong

### [Tell failure from rejection](fail-and-reject.md)

| What | Why |
|---|---|
| Activities that declare their business outcomes | So the process engineer connects paths and does not inspect results |
| Activities that fault with a stable code, a category and a clear message | So incidents can be triaged, and the same failure has the same code everywhere |
| A short published list of fault codes and categories | So reusable activities built by process engineers use the same ones |
| Compensations for each activity that writes to another system | So the process engineer can put the write in a compensation scope |
| A custom incident strategy, when the two built-in ones do not fit | For example to route certain fault categories to another team |
| A scope activity for a duty that must be fulfilled however the work inside it ends | For example releasing a reservation. See [Protect an entity](protect-an-entity.md) |

### [Undo partial work](undo-partial-work.md)

| What | Why |
|---|---|
| An undo activity for every activity that writes to another system | So the write can be a step with a compensation |
| Writes and undos that use the operation key the engine gives them | So a repeat after a crash or a retry does not write twice |
| An undo that works whether or not the write happened | So a write with an uncertain outcome can still be settled |
| A fault with the category `outcome-unknown` when a call timed out and the activity cannot tell whether the write happened | So the scope treats the step as possibly done and settles it |
| A result on the write activity that carries what the undo needs | So the process engineer can bind it |

### [Protect an entity from concurrent change](protect-an-entity.md)

| What | Why |
|---|---|
| Write activities that refuse an outdated write and report it as an outcome | So most processes need no reservation at all |
| **Reserve** with the outcomes Reserved and In use, and an expiry with a sensible default and an upper limit | So "in use" is a business path and no reservation is unlimited |
| **Release** that succeeds when the reservation is already gone or expired | So releasing twice, or after expiry, is harmless |
| A reservation result that Release takes as input | So the process engineer binds it and does not copy tokens through variables |
| **Hold reservation**: takes the reservation and returns it, and does nothing else | So a compensation scope has a first step that carries Release as its undo |
| Optionally, one scope activity that reserves, runs the activities placed inside it, and releases however they end | So the three parts cannot be drawn apart. Build it once the pattern is used in several processes |

### [Survive a repeated request](repeat-safely.md)

| What | Why |
|---|---|
| Write activities that pass the operation key of the step to the other system | So that system applies the write at most once, also after a crash or a retry |
| A registration activity per kind of business request, with the outcomes Registered and Already registered | So the business check is one step and not a query plus a script |
| An "imported before?" check that reads the system of record | So an import can be run again safely |
| A caller-side rule: the client sends the key and repeats it | So retries by your own applications are safe too |
| The agreement with the owner of each system that it accepts and remembers the key | So "at most once" holds on the other side |

## Volume and people

### [Run a job over many items](process-many-items.md)

| What | Why |
|---|---|
| A selecting activity per source, which returns a batch of at most 1,000 item keys and the outcome "No more items" | So paging is not drawn or scripted |
| A selection that marks the items it hands out, or that selects by a state the per-item workflow changes | So a second run does not pick up the same items |
| "Open job run" with the outcomes Opened and Already running, and a job run record behind it | So two runs of one job do not overlap |
| "Record item result" for the per-item workflow, and "Summarise job run" that returns the totals | So the summary does not depend on a shared variable |
| The standalone trigger features in the host, with permissions for who may manage, enable and pause | So operations switches a job on and off without a deployment |

### [Hand a case to a person and continue](people-in-the-process.md)

| What | Why |
|---|---|
| The user task features in the host, with the inbox and the form editor, and the permissions to read, act on and manage tasks | So people can find and complete their work |
| Groups that match the teams of the business | So a task is assigned to "Underwriting" and not to a named person |
| The four-eyes rule: a task access rule that refuses the person who decided the related task, or a check activity with the outcome "Same person" | So the rule holds for every process and is not a script |
| Forms, or a form provider for an existing form system | So the person enters values that are validated |
| Activities that fetch what a task refers to | So tasks stay small and the data stays in its own system |
| A task screen in the business application, when people do not work in Studio | So staff decide where they already work; the same tasks are available through the API |

## Keeping track

### [Leave a business audit trail](audit-trail.md)

| What | Why |
|---|---|
| A recording activity for the system of record, named after the business event or with the event as an input | So the business record is one visible step with business values |
| That activity written to use the operation key | So a repeated step does not record the event twice |
| A decision activity that returns the rule set, its version and the reasons, where a decision is made by another system | So the explanation can be recorded |
| The logging of the host routed by category, with the workflow instance id kept on every entry | So Log entries of processes end up where operations looks |
| Capture and retention settings for run history that match the data rules of the organisation | So the technical history does not keep personal data longer than allowed |
| A way to get from a business record to the run, for example the run id or the correlation id stored with the record | So a question about a case leads to the technical history while it exists |

### [Measure the process](measure-the-process.md)

| What | Why |
|---|---|
| The dashboard features in the host, with the workflow questions and the permission to read them for the owners | So run counts, failure rate and duration can be read without an engineer |
| A recording activity that stores the business result, its reason, the milestone times and the correlation id | So business results can be counted long after the run is gone |
| A dataset for the dashboards over those business records, with result, reason and product as fields | So the owner can ask for straight-through share and rejection reasons per product |
| Figures per milestone over many runs: an export of the run history to the reporting store, or times written by the recording activity | So cycle time and waiting time per phase can be reported and analysed |
| Retention of runs and of telemetry that matches the period the owner reports on | So last year's figures are still there |
| The telemetry of the host sent to the built-in receiver or to the organisation's own monitoring, with the logging routed by category | So technical speed and load are watched apart from business measures |
| Fixed lists for reasons, as outcomes or as values of a decision table | So reasons can be counted and are not free text |

### [Test a workflow and stand in for its surroundings](test-and-mock.md)

| What | Why |
|---|---|
| Unit tests for every connector activity, with `ConnectorHarness` | So the call, the mapping and the failure behaviour are proven without a running system. The harness gives in-memory secrets and connections and records the requests |
| The same connection names in every environment, each with its own address and credentials | So a workflow moves between environments unchanged |
| A stand-in service for each system that has no test instance, reached through the test connection | So a missing system is replaced outside the workflow set |
| A test environment that the process engineers' Studio connects to | So a Test Run never touches production systems |
| A release step that selects what goes to production | So test workflows and stand-ins stay behind |
| A scenario runner for the pipeline. It starts each scenario through the runtime API, delivers what the run waits for, reads the status and the history of the run, and compares them with the expectation | So every path is tried again after every change, and a regression is found before publication |
| Stand-ins whose answer is chosen by the test data, including a rejection, a slow answer and a failure | So each path can be reached without a change in the workflow |
| A coverage report: the steps and outcomes of the published workflow that are in no scenario's history | So path coverage is a number, and a path without a test is visible |
| Deadline periods as named settings, with short values in the test environment | So a deadline path is tested in seconds |

## Running and changing

### [Operate and recover runs](operate-and-recover.md)

| What | Why |
|---|---|
| Retry with back-off inside every connector activity, for failures that can pass: a time-out, a refused connection, a "try again later" answer | So the diagram has no retry loop and every call to a system behaves the same |
| The number of attempts, the waiting time and the time-out as host settings per connection or per system | So operations can change them without a new version of a workflow |
| A fault with a stable code, a category and "can be retried", raised only when the attempts are used up | So the operator knows whether a retry after repair makes sense |
| Operation keys passed to the receiving system on every write | So a retried step does not write twice. See [Repeat safely](repeat-safely.md) |
| An alert when a run faults, an incident stays open or a run is parked, built on the runs API and on the host's logs and telemetry | So the owning team is told and does not have to look |
| A runbook per fault code: what it means, who repairs it, whether to retry | So recovery does not depend on one person |
| A custom incident strategy, when certain fault categories need other handling | The two built-in ones cover stop and continue |
| Host settings for the reply deadline of HTTP endpoints and for how long finished, cancelled and faulted runs are kept | So callers get an answer in time and old runs are removed by rule, not by hand |
| Roles that give operations `workflows/runtime:manage` without the right to change or publish workflows | So recovering a run and changing a process stay apart |

### [Change a process that has runs in flight](change-a-running-process.md)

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

## Waiting, time and parallel work

### [Wait for something outside the workflow](wait-for-an-event.md)

| What | Why |
|---|---|
| A published list of events: the name, which business key is the correlation id, and a named type for the payload | So the publisher and the waiting workflow agree without reading each other's diagram, and the waiting workflow picks fields of the payload by name |
| An adapter for every outside signal that is not an HTTP call: a queue message, a file that arrives, a change in a database | So the signal reaches the host as a call-back on a waiting HTTP Endpoint, or as a delivery to a trigger whose workflow publishes the event with its key. The workflow never polls |
| An application-owned event producer for a standalone Event trigger, with its own authorisation | So an event that starts work comes from a trusted source and can be paused, inspected and retried by operations |
| A stable identifier on every delivery | So a signal that is sent twice is taken once |
| A "get state" operation on every connector activity that starts work elsewhere, and a way to have an answer sent again | So a missed or late answer can be recovered. See [Call another system](call-a-system.md) |

### [Act when something takes too long](deadlines.md)

| What | Why |
|---|---|
| Operations that refuse a change that comes too late, with an outcome: "Already paid", "Offer cancelled" | So the system that owns the entity decides when both paths act at the same moment. See [Protect an entity from concurrent change](protect-an-entity.md) |
| An "escalate" activity that informs the responsible person of a team, with the case, the step and the reason | So escalation is one step with a business name, and not a mail composed in a script |
| Connector activities that set their own timeout from the connection and report "no answer in time" in one agreed way | So the process engineer does not tune seconds per call. See [Call another system](call-a-system.md) |
| A "get state" operation for every operation that starts work elsewhere | So the deadline path can ask once before it declares the answer missing |
| An undo for every operation the "too late" path must take back | So "cancel the offer" is a step and not a note for operations. See [Undo partial work](undo-partial-work.md) |
| The agreed periods as named settings, when the business changes them without a new version of the process | So "30 days" is not typed in twelve diagrams. See [Use configuration, constants and feature flags](configuration.md) |

### [Do work in parallel](parallel-work.md)

| What | Why |
|---|---|
| Connector activities that are safe to run next to each other: no shared state, one result per call | So three calls to three systems can overlap |
| Connector activities that declare they are safe to run in the background (`[BackgroundExecutionSafe]`), with that placement set on the steps whose calls must overlap | So a slow call in one branch does not hold up the other branches |
| Activities that return their result and do not write workflow variables themselves | So the process engineer decides where each result goes, and the validation sees every write |
| A limit per connection on calls at the same time, where the other system needs one | So parallel branches and parallel runs do not overload it |
| For a counter or a balance that several branches must update: one activity that does the update in the owning system | So no update is lost. A workflow variable is not the place for a shared total |

### [Keep a process alive for days or months](long-running-process.md)

| What | Why |
|---|---|
| Activities that stay compatible with earlier versions of themselves: no removed input, no changed meaning | So runs that started months ago still work after a deployment. See [Change a process that has runs in flight](change-a-running-process.md) |
| Activities that use the operation key the engine gives them for every write to another system | So a step that runs again after a crash does not write twice. See [Undo partial work](undo-partial-work.md) |
| A host default for the persistence mode that fits the organisation | So a process engineer who chooses nothing gets a sound default |
| A view or report of open runs by age and by step | So old runs are seen before a customer calls |
| A store for large content, with activities that take and return references | So the run stays small. See [Handle large or sensitive values](payloads.md) |
