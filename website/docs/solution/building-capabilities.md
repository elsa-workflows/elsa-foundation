# Building capabilities

This page is for the platform team: the people who build the building blocks that workflow engineers use. Today the platform team builds them in .NET. [Extending the toolbox](../best-practices/extending-the-toolbox.md) explains the same building blocks for the workflow engineer. It tells what they are, when you need one and how to ask for it. This page tells how to build them well, and what each page of the [best-practices guide](../best-practices/README.md) asks for.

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
7. **Keep its contract stable.** A published workflow uses the newest installed version of the activity with the same major number. Within a major version, do not remove or rename an input, output or outcome. Do not add an outcome and do not change a meaning. A change that breaks the contract gets a new major version. The old major version stays installed while workflows and their runs use it. See [Keep the contracts a workflow depends on stable](../best-practices/keep-contracts-stable.md).
8. **Release tests with it.** A workflow engineer cannot debug your activity.

## What the default host does not run yet

The default host refuses to publish a workflow with an installed activity that no composed feature registers, or that waits. An installed activity that runs in the background, or that has a connection or credential input, runs. Its connection or secret resolves only when the host composes connections and secret resolution. An installed activity with child activities runs if it derives from `CompositeActivity` and you register it with `AddActivity`. It must run in the turn, and it must not have a connection or credential input. The pages of the best-practices guide describe these activities in their designed form. They mark the capability *Not yet run by the default host*.

## What each page asks of you

The tables below come from the "Building blocks" section of every page. Each table links to the page that explains why.

## Before you draw

### [Scope a process before you draw it](../best-practices/scope-a-process.md)

| Building block | Kind | You need it when |
|---|---|---|
| The triggers the start events need, with standalone triggers in the host | Trigger | The process starts with steps that get what the trigger should deliver |
| Services for queries and calculations that hold no procedure | Service | Many workflows return data and have no decision and no wait |
| Activities for the technical steps the main path uses | Activity | The first diagram cannot be the main path alone, because technical steps fill it |
| User task forms that show a proposal and take a correction | Activity | Every case goes to a person because there is no way to show a proposal |
| A controlled owner tag, such as an owning team, with the agreed owners as its values | Pick list | Nobody can list the workflows of one owner |
| Figures per step: how often a person changed the proposal, and why | Report | The owner cannot decide what to automate next |

### [Draw a diagram people can read](../best-practices/readable-diagram.md)

| Building block | Kind | You need it when |
|---|---|---|
| Activities with a business display name and a short description | Activity | Steps carry the name of their activity type, with or without a number |
| Activities that return a result in the shape the next step needs, and connector activities that do their own lookup, token and mapping | Connector activity | The same three steps come before every call to a system. Or more than one step in ten sets a variable or runs a script |
| Activities with declared outcomes that carry business names | Activity | Paths are named after status codes because the activity returns a code |
| A check that runs the diagram checks of step 10 over the exported definitions, in the delivery pipeline | Check in the pipeline | Diagrams grow past the limit, and nobody sees it before a review |
| A short list of agreed terms and step names for the domain, in the folder of the process | Agreement | The same step has three different names in three diagrams |

## Entering and leaving

### [Offer a process over HTTP](../best-practices/expose-http-api.md)

| Building block | Kind | You need it when |
|---|---|---|
| A validation activity for requests | Activity | Scripts check a request, or "not valid" has more than one shape of findings. See [Validate input and report errors](../best-practices/validate-input.md) |
| One answer shape: an activity or a shared function that builds the standard body and headers | Activity | Every response carries the same script that builds headers, or two shapes of failure body are in use |
| Business permissions for endpoints | Permission | Workflow engineers copy a policy name from another endpoint. See [Control who may start, act, see and change](../best-practices/control-access.md) |
| Authentication of callers on the host, before the request reaches the endpoint | Host setting | Endpoint workflows start with steps that read the caller from a token |
| The base path of the HTTP routes | Host setting | Routes of one API start with different paths |
| The HTTP reply deadline (30 seconds unless changed) | Host setting | Callers that wait get 408, or nobody knows how long "answer when done" may take |
| The largest request body (1 MiB unless changed) | Host setting | Callers get 413 for requests the business expects |
| Standalone triggers in the host | Trigger | A diagram starts with two triggers that join, or the same process exists once for the schedule and once for the request |
| A plain API next to the host for questions that hold no process | Service | Endpoint workflows read data and return it, with no decision and no write |

### [Validate input and report errors](../best-practices/validate-input.md)

| Building block | Kind | You need it when |
|---|---|---|
| A validation activity, such as "Validate application" or one general "Validate against schema", with the outcomes Valid and Invalid and a typed list of findings | Activity | A validation takes several steps (get the schema, act on "schema not found", validate), or a long script checks fields one by one |
| Schema names offered as a list on the validation activity | Pick list | Workflow engineers copy a schema into an activity input or a variable default |
| A schema store that keeps schemas by name and version, readable by the documentation of your API as well | Host setting | Workflow engineers copy schemas between workflows, or the API documentation and the validation disagree |
| A rule set input on the validation activity, or a decision table, for rules across fields | Decision activity | A hand-written script checks rules that a schema cannot express |
| The standard "not valid" answer, so every 400 body has one shape | Activity | A script maps validation findings to the failure body, and workflow engineers copy that script |

### [Report the result to whoever started the process](../best-practices/notify-the-caller.md)

| Building block | Kind | You need it when |
|---|---|---|
| A call-back activity per kind of caller, named after the business act, such as "Report result to intermediary". Outcomes: "Delivered", "Not delivered", and "Refused" if the recipient can refuse a report | Connector activity | The workflow builds the report from a mapping, a token step and an HTTP call |
| A named connection per recipient or per kind of recipient | Connection | A script selects the address or message format of the recipient |
| Repeated attempts for short failures inside the call-back activity, before it ends with "Not delivered" | Connector activity | A single failed call ends the report, or the workflow engineer draws the retries in the workflow |
| The [operation key](../glossary.md#operation-key) sent with the report, so the recipient can drop a second copy | Connector activity | A recipient gets the same result twice and acts on it twice |
| A delivery record per attempt: recipient, reference, time and the answer of the recipient | Report | Nobody can say if a given caller got a given result |
| The reference, the result messages and what a repeat looks like, agreed with each caller | Agreement | A caller cannot match a result to its request |

## Access

### [Control who may start, act, see and change](../best-practices/control-access.md)

| Building block | Kind | You need it when |
|---|---|---|
| The business permissions from the matrix, registered with the host | Permission | A workflow engineer asks which policy name to type, and the answer is "copy it from that other endpoint" |
| Roles that match the business roles, each with its permissions | Permission | A role exists that matches no row of any matrix, or a grant of access needs a change of code |
| The mapping from the identity provider to roles: claim mapping for callers that present a token, provisioning for people who sign in | Host setting | Group or scope names of the identity provider appear in workflows or policy names |
| A named policy in host code, only where a permission is not enough, such as a client certificate that the endpoint needs | Permission | An endpoint needs a condition that no permission expresses |
| Authentication of callers on the host, before the request reaches the endpoint | Host setting | Workflows read the caller from a token |
| The list of public endpoints, each with its reason, kept with the pipeline checks | Agreement | Nobody can say whether an open endpoint is open on purpose |
| A pipeline check that refuses a wrong setting of Authorize and Policy. It refuses Authorize on and no Policy, and a Policy with Authorize off. It also refuses Authorize off on an endpoint that is not on the public list, and a Policy that is not registered | Check in the pipeline | Only a reviewer who sees a wrong setting by chance finds it |
| Separate tenants where two parties must not see the workflows, runs or connections of the other party | Host setting | The name of a customer appears in a policy name |
| A published copy of what is in force: permissions, roles, who holds what | Report | Nobody on the business side has seen the list of permissions |

### [Use the caller's identity in the process](../best-practices/caller-identity.md)

| Building block | Kind | You need it when |
|---|---|---|
| One mapping from claim to caller fact, for example "calling party" from the claim that holds the party's identifier | Host setting | A workflow input has the name token, claims, user or headers. Or a workflow engineer asks how to read a claim |
| An entry point that authenticates the caller and gives the caller facts to the workflow as its declared inputs. The caller cannot set the facts itself | Trigger | Several workflows start with the same steps to know which partner calls. Or a workflow trusts a field in the request that names the caller |
| A look-up of the calling party in a registry of parties, with what differs per party: the kind of party, how to report, which products | Activity | A script gets the per-party settings, or a condition contains the name of a partner |
| One connection per system that the process calls, with rights that fit what the process does | Connection | A variable holds a token, or a step forwards a token to another system |
| For a system that must know the end user: an activity that takes the calling party as a business input | Connector activity | A step sends the credentials of the caller to another system |

## Working with other systems

### [Call another system](../best-practices/call-a-system.md)

| Building block | Kind | You need it when |
|---|---|---|
| "Get policy" and one activity for each business operation on a system | Connector activity | The same Send HTTP Request, with the same settings, is in more than one workflow. Or a request needs more than an address and a body |
| An activity that replaces a reusable activity with only one call | Connector activity | A reusable activity has a fixed technical input and output, no business decision and many callers. All callers give it the same constant, such as the name of the system |
| Outcomes with the names of the business answers, and a fault when the system is not available or gives an answer outside its contract | Connector activity | A caller reads the content of the result to know if the call was successful |
| A named connection for each system, in each environment | Connection | Without it, a person types an address, a token or a key into a step, a header or a variable. Or a script makes an address or reads credentials |
| Connections and secret resolution composed in the host | Host setting | A step faults because no connection applicator or secret store is composed |
| Credentials in the secret store, with a reference from the connection | Host setting | A definition or a run contains a credential |

### [Map data between shapes](../best-practices/transform-data.md)

| Building block | Kind | You need it when |
|---|---|---|
| A mapping activity: the source message and the mapping name in, a typed message out. Each mapping has a name and a version | Activity | An activity input contains a mapping of many lines. Or a step gets a mapping script from a store and runs it in place |
| The mapping names as a pick list on the mapping activity | Pick list | A person types a mapping name into a step |
| Registered types for the messages that workflows exchange | Host setting | Most variables have a free-form type |
| A script library with the shared functions | Script library | The same function body is in more than one script |
| Host functions for what a script cannot do itself, such as a look-up in reference data | Host function | A script needs data that only the host can reach |
| Activities that return the right shape | Activity | Steps named "Fix …", "Convert …" or "Temp …" follow a call or a mapping |

### [Start work in another domain and learn the result](../best-practices/hand-off-between-domains.md)

| Building block | Kind | You need it when |
|---|---|---|
| A connector activity per operation of a domain that runs elsewhere, named after the request: "Register party" | Connector activity | A workflow builds a query or message of another domain by hand. Or one generic "call other domain" step takes the kind of request as an input |
| A named connection to that domain | Connection | A workflow selects a connection or a path with a string to reach another domain |
| Named types for the request and the result of each hand-off | Activity | Two domains each hold a copy of the message format of the other domain |
| An event source for results that arrive from outside the host | Trigger | A caller polls another domain to know whether its request is complete |
| A published list of the hand-offs of each domain: request, inputs, outputs, answers, event names | Agreement | A workflow engineer of another domain must open the workflows to know how to use them |

## Deciding

### [Make a business decision](../best-practices/decide.md)

| Building block | Kind | You need it when |
|---|---|---|
| Decisions enabled in the host | Host setting | Rules are in scripts or settings. Or a person changes a rule with an edit of a workflow |
| Access to the decision tables for the domain experts who own them | Permission | A domain expert asks the workflow engineer what the rule is |
| A decision activity per decision that a table cannot hold, with the answers as declared outcomes | Decision activity | An activity returns a numeric status, and every workflow that uses it has the same Switch on the same numbers |
| The reasons and the rule set version in the result of a decision activity | Decision activity | A service decides and the workflow receives only yes or no |
| Activities whose typed results hold the facts that decisions need | Activity | A script or a mapping produces a flag, and a decision in the diagram reads only that flag |
| Import of existing tables in DMN | Host setting | The business already keeps its rules as DMN tables |

### [Vary behaviour per product or party](../best-practices/vary-per-product.md)

| Building block | Kind | You need it when |
|---|---|---|
| The product list as a pick list on every activity input that takes a product | Pick list | A person types a product name into a condition or an input |
| One source for that list, shared with the product table and with other systems | Agreement | A product has different spellings in different places, or a script maps a product name to a key |
| Activities whose per-product behaviour is an input, with the allowed values as a pick list | Activity | A Switch around a step chooses how the process does that step |
| Access to the product table for its owners | Permission | A new product needs the platform team |
| The published workflows as a list, offered when someone makes a row of the product table | Pick list | A person types a workflow id into the product table by hand |
| A check that every workflow id in the product table is published in every environment that uses the table | Check in the pipeline | A product table holds workflow ids for a computed Dispatch Workflow target |

## Structure

### [Build a process from sub-processes](../best-practices/compose.md)

| Building block | Kind | You need it when |
|---|---|---|
| An activity for each technical step that the sub-processes need: a call, a mapping, a lookup | Activity | A reusable activity has a technical name, a fixed technical input and output, no business decision and many callers |
| A setting for a value that each caller gives in the same way | Setting | Callers give the same constant to a reusable activity each time |
| Named types for the values that cross a boundary | Activity | Inputs and outputs have the type "object" because no named type exists |
| Reusable activities turned on in the host, to build them and to run them | Host setting | Workflow engineers cannot build, publish or upgrade sub-processes |
| A list of the published workflows and the version of each reusable activity that they use | Report | Nobody knows which callers run which version of a sub-process |

### [Keep process context through the steps](../best-practices/carry-context.md)

| Building block | Kind | You need it when |
|---|---|---|
| Named types for the business facts, such as a policy number, money and a period | Activity | Variables have the type "object" because Studio does not offer the correct type |
| Activities that take business values as inputs and never a "context" | Activity | An activity has one input with the name "context", "data" or "request" |
| A start request through the API that contains the reference of the caller as the correlation id | Agreement | A script at the start of each workflow makes the correlation id |

### [Use configuration, constants and feature flags](../best-practices/configuration.md)

| Building block | Kind | You need it when |
|---|---|---|
| A named settings function for each group of settings. It returns the one value that you ask for, as JSON, and never a secret | Host function | A script reads a full settings object to use one field of it. Or many scripts contain the same lines that find an entry by key |
| Named settings, such as the number of days that a quote is valid | Setting | Somebody types a constant that the business can change into a step or into the default of a variable |
| Small helper functions, where a setting needs a calculation around it | Script library | More than one script contains the same calculation around a setting |
| Pick lists on activity inputs, fixed or from data, for product codes, schema names, mapping names, tenants and parties | Pick list | The default of a variable contains a schema key, a product code, a tenant id or a party id. Or you type the same code in more than one workflow |
| A named connection for each system | Connection | The default of a variable contains an address or a connector key |
| A decision table or a decision activity for each feature flag that changes the process | Decision activity | A script or a condition reads a flag |
| A published list of the setting names and the meaning of each | Report | A workflow engineer cannot find a setting without reading code |

### [Keep large and sensitive values safe](../best-practices/payloads.md)

| Building block | Kind | You need it when |
|---|---|---|
| Store activities: "Store document" returns a reference, "Get document" and "Delete document" take one | Activity | A workflow calls a store with Send HTTP Request. Or the workflow saves the same document at more than one point "to be sure" |
| Activities that get, use and drop a value, such as "Add documents to claim file". It takes references and returns a status | Activity | Variables contain full messages that only one later step reads |
| A connection for each system that needs a key | Connection | The name of a variable is a token, a key or a connection description. Or a script makes a header from a credential |
| Credential inputs on activities that need a key and have no connection | Activity | Somebody types a key into an input, or an input reads a key from a variable |
| Sensitive inputs on activities that take personal data | Activity | A bank account number is visible in the inputs of a step |
| A mark on each input that an activity copies into its result, its own stored data or a fault | Activity | Somebody can read a secret in a run, because the secret is bound to such an input |
| A secret store, with rotation | Host setting | A definition, an export or a run contains a secret |
| Retention, deletion and access rights for the document store | Agreement | Nobody knows how long the store keeps a document, or who deletes it |
| The host limit for the size of a request | Host setting | The host refuses a request with a large file, and nobody knows which limit applied |

## When things go wrong

### [Tell failure from rejection](../best-practices/fail-and-reject.md)

| Building block | Kind | You need it when |
|---|---|---|
| Activities that declare their business outcomes | Activity | A decision after a step tests a success flag or a status code that the activity returned |
| Activities that fault with a stable code, a category and a clear message | Activity | Operators cannot sort the incidents. Or the same failure has different codes in different places |
| A short published list of fault codes and categories | Agreement | Reusable activities use codes and categories that nobody else knows |
| An undo activity for each activity that writes to another system | Undo activity | A write needs an undo when a later step fails, and somebody draws the undo by hand |
| A custom incident strategy, when the two built-in strategies do not fit | Host setting | Some fault categories must go to another team |
| A scope activity for a duty that the workflow must do, however the work inside it ends | Activity | A reservation must be released on each way out. See [Protect an entity from concurrent change](../best-practices/protect-an-entity.md) |

### [Undo partial work](../best-practices/undo-partial-work.md)

| Building block | Kind | You need it when |
|---|---|---|
| An undo activity for each activity that writes to another system | Undo activity | A write activity exists without an undo activity. Or a failure message asks for manual intervention |
| Writes and undos that use the operation key from the host | Activity | A repeat after a crash or a retry writes twice |
| An undo that works if the write happened or not | Undo activity | An undo activity fails when it has nothing to undo |
| A fault with the category `outcome-unknown`, when a call timed out and the activity cannot know if the write happened | Activity | The workflow treats a write with an uncertain result as not done, and leaves it in place |
| A result on the write activity that contains what the undo needs | Activity | You cannot bind the undo to the result of its step |
| The other system applies a write a maximum of once for each operation key. It undoes the write for that key. It refuses a late write when the undo is already there | Agreement | A workflow uses a scope for a system, but the owner of that system did not agree to this |

### [Protect an entity from concurrent change](../best-practices/protect-an-entity.md)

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

### [Survive a repeated request](../best-practices/repeat-safely.md)

| Building block | Kind | You need it when |
|---|---|---|
| Write activities that send the operation key of the step to the other system, and say "safe to repeat" in their description | Activity | A run fails with "already exists" from another system. Or a write activity sends no key that the other system can recognise |
| A registration activity per kind of business request, with the outcomes Registered and Already registered | Activity | Two runs exist for one business request. Or a script searches earlier records to know if a request is new |
| An "imported before?" check that reads the system of record | Activity | An import stops at the first known file |
| A rule for each caller: it sends a request key with a start and sends the same key on a retry | Agreement | A workflow makes its own identifier for a request at the start. Or a caller must wait and must not retry |
| The agreement with the owner of each system that the system accepts and remembers the operation key | Agreement | A write activity sends a key, but nobody knows if the other system checks it |

## Volume and people

### [Run a job over many items](../best-practices/process-many-items.md)

| Building block | Kind | You need it when |
|---|---|---|
| A selection activity per source, which returns a batch of at most 1,000 item keys and the outcome "No more items" | Activity | A script in the job workflow moves a page number or a cursor forward |
| A selection that marks the items it gives out, or that selects by a state that the per-item workflow changes | Activity | A second run takes the same items as the first |
| "Open job run" with the outcomes Opened and Already running, and a job run record behind it | Activity | Two runs of one job overlap. Or a job depends on a setting that allows one run at a time |
| "Record item result", which stores the result with the job reference | Activity | The job workflow adds results to a list variable after every item |
| "Summarise job run", which returns the totals for a job reference | Activity | The only report of a job is "started" |
| Standalone triggers in the host, with permissions for who may manage, enable and pause them | Host setting | A script reads a schedule or an "enabled" flag from a setting. Or a schedule is far in the future to mean "off" |

### [Hand a case to a person and continue](../best-practices/people-in-the-process.md)

| Building block | Kind | You need it when |
|---|---|---|
| User tasks in the host, with the inbox and the form editor | Host setting | A workflow creates a ticket in another system through a call and then ends |
| Permissions to read, act on and manage tasks, held by the roles of the business | Permission | People cannot see the tasks that they must decide. Or they can act on tasks of another team |
| Groups that match the teams of the business | Host setting | A task goes to a named person because the team has no group |
| The four-eyes rule: a task access rule that refuses the person who decided the related task, or a check activity with the outcome "Same person" | Permission | A script compares two user ids. Or someone can switch a four-eyes check off |
| Forms, or a form provider for an existing form system | Host setting | A person types a reason or an amount in a free text field without checks |
| Activities that get what a task refers to | Activity | The workflow copies the whole case, with all documents, into the task |
| A task screen in the business application, through the task API | Agreement | Staff do not work in Studio and decide in another application |

## Keeping track

### [Leave a business audit trail](../best-practices/audit-trail.md)

| Building block | Kind | You need it when |
|---|---|---|
| A recording activity for the system of record, named after the business event or with the event as an input | Activity | A business event must be visible later. Or a script makes a "history" object and sends it at the end |
| The recording activity uses the [operation key](../glossary.md#operation-key) | Activity | Always: a repeated step must not record the event twice |
| Results that name the system that answered and its version, for calls to services and rule engines | Activity | The workflow cannot tell which version of a service or rule set answered |
| A decision activity that returns the rule set, its version and the reasons, when another system makes the decision | Decision activity | A service decides, and the workflow receives only yes or no |
| Host logging sent to places by category, with the run id on every entry | Host setting | Log entries of workflows do not get to the place where the operator looks |
| How long the host keeps run history, and which values it stores | Host setting | The technical history keeps personal data longer than allowed. Or the history is gone before support needs it |
| A link from a business record to the run, such as the run id or correlation id stored with the record | Activity | Nobody can trace a question about a case to the technical history |

### [Measure the process](../best-practices/measure-the-process.md)

| Building block | Kind | You need it when |
|---|---|---|
| Dashboards in the host, with the workflow questions and the permission for owners to read them | Host setting | Someone opens runs one by one to calculate an average |
| A recording activity that stores the business result, its reason, the milestone times and the correlation id | Activity | A workflow makes counters or timestamps in variables and sends them to another place at the end |
| A dataset for the dashboards over those business records, with result, reason and product as fields | Report | The report of the owner comes from log lines. Or someone counts rejections with a search for a word in a message |
| Figures per milestone over many runs: an export of the run history to the reporting store, or times that the recording activity writes | Report | Every team has its own spreadsheet with its own definition of cycle time |
| Retention of runs and of telemetry that matches the period that the owner reports on | Host setting | Figures change when the host removes old runs |
| The telemetry of the host sent to the built-in receiver or to the monitoring of the organisation, with the logging sent by category | Host setting | The operator cannot watch technical speed and load apart from business measures |
| Fixed lists for reasons, as outcomes or as values of a decision table | Pick list | Rejection reasons are free text |

### [Test a workflow and stand in for its surroundings](../best-practices/test-and-mock.md)

| Building block | Kind | You need it when |
|---|---|---|
| The same connection names in each environment, each with its own address and credentials | Connection | A person changes a workflow when it moves between environments. Or a connector key in the configuration points to a mock |
| A stand-in service for each system that has no test system, behind the test connection | Connection | A person builds a mock of a system as a workflow with an endpoint |
| Stand-ins whose answer the test data chooses: a rejection, a slow answer and a failure | Connection | You can reach a rejection path or a failure path only if you change the workflow |
| A test environment that Studio connects to | Host setting | Workflow engineers publish to production and look at the result to test |
| Tests for each connector activity that run without a live system | Check in the pipeline | You see the mapping or the failures of a connector activity only in a run of a workflow |
| A release step that selects what goes to production | Check in the pipeline | A workflow with "Mock" or "Test" in its name is published in production |
| A scenario runner that starts each scenario, sends what the run waits for, and compares the run with the expected result | Check in the pipeline | One person tests a change and runs the main path once |
| A coverage report: the steps and outcomes of the published workflow that are in no run of a scenario | Report | A rejection path fails in production, and nobody knows when it last worked |
| Deadline periods as named settings, with short values in the test environment | Setting | A deadline scenario waits for the real period |

## Running and changing

### [Keep the contracts a workflow depends on stable](../best-practices/keep-contracts-stable.md)

| Building block | Kind | You need it when |
|---|---|---|
| Activities whose contract stays compatible within a major version | Activity | A new release of an activity breaks workflows that nobody changed |
| The old major version of an activity, installed while workflows and runs use it | Host setting | A run that started months ago faults because its activity version is not there |
| A list of the published workflows that use each setting, script function, connection and event | Report | Nobody knows what a change to a setting or a library will reach |
| Named settings that steps read through a host function, instead of values typed into steps | Setting | A person types a value that can change into many workflows |
| A review of changes to settings, script libraries, connections and events in the delivery pipeline | Check in the pipeline | A change to a shared part reaches production without a review |
| Agreed contracts with other systems: fields, answers, versions | Agreement | A change in another system breaks a workflow without a warning |

### [Change a process that has runs in flight](../best-practices/change-a-running-process.md)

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
| Separate rights to change and to publish, for workflows and for decision tables | Permission | The person who made a change publishes it without a decision. See [Control who may start, act, see and change](../best-practices/control-access.md) |

### [Operate and recover runs](../best-practices/operate-and-recover.md)

| Building block | Kind | You need it when |
|---|---|---|
| Retries with back-off in each connector activity, for failures that can pass: a time-out, a refused connection, a "try again later" answer | Connector activity | A person draws a loop with a counter and a Delay around a call. Or nobody knows how many attempts a call gets |
| The number of attempts, the waiting time and the time-out for each connection or system | Host setting | Somebody finds a missing time-out in production. Or a change to a retry needs a new version of a workflow |
| A fault with a stable code, a category and "can be retried", only after the last attempt | Connector activity | Each incident has the same code and a technical message |
| Operation keys that each write gives to the other system | Connector activity | An operator retries a run, and the customer gets two letters |
| A warning when a run faults, when an incident stays open or when the host parks a run | Report | The operator learns about a faulted run from the customer. Or faulted runs are weeks old |
| A runbook for each fault code: what it means, who repairs it, and if a retry helps | Agreement | Recovery depends on one person |
| An incident strategy for fault categories that need an answer other than stop or continue | Host setting | Neither Fault nor Continue with incidents fits a category of failure |
| The reply deadline of HTTP endpoints, and how long the host keeps finished, cancelled and faulted runs | Host setting | Callers wait too long for an answer. Or a person removes old runs by hand |
| Roles that give the operator `workflows/runtime:manage` without the right to change or publish workflows | Permission | The people who recover runs can also change the workflow |

## Waiting, time and parallel work

### [Wait for something outside the workflow](../best-practices/wait-for-an-event.md)

| Building block | Kind | You need it when |
|---|---|---|
| A published list of events: the name, the business key that is the correlation id, and the fields of the payload | Agreement | Event names contain a business key, for example a policy number. Or the waiting workflow does not know which fields the payload has |
| One agreed way to write each business key | Agreement | Two workflows write the same key in different ways, for example with and without leading zeros |
| An adapter for each outside signal that is not an HTTP call: a queue message, a file that arrives, a change in a database | Trigger | A workflow runs on a timer only to see if something arrived. Or an operator continues a run each time a message arrives |
| A producer for a standalone Event trigger, owned by the application, with its own authorisation | Trigger | An event that starts work comes from a source that nobody can pause, inspect or retry |
| A stable identifier on each delivery | Trigger | The host takes a signal twice when the sender sends it twice |
| A "get state" operation on each connector activity that starts work in another system, and a way to get an answer again | Connector activity | A deadline path cannot know if the answer came before the wait started. See [Call another system](../best-practices/call-a-system.md) |

### [Act when something takes too long](../best-practices/deadlines.md)

| Building block | Kind | You need it when |
|---|---|---|
| Operations that refuse a change that comes too late, with an outcome such as "Already paid" or "Offer cancelled" | Connector activity | One step cancels an offer and another activates it in the same minute. Or a late payment gets lost or activates the policy |
| An "escalate" activity that informs the responsible person of a team, with the case, the step and the reason | Activity | A script writes the escalation mail. Or a manager must search the group queue to find an overdue task |
| Connector activities that set their own timeout from the connection and report "no answer in time" in one agreed way | Connector activity | Many workflows set their own seconds for each call. See [Call another system](../best-practices/call-a-system.md) |
| A "get state" operation for every operation that starts work elsewhere | Connector activity | A deadline path cannot know if the other system did the work after all |
| An undo for every operation that the "too late" path must cancel | Undo activity | The "too late" path ends in a step called "notify operations". See [Undo partial work](../best-practices/undo-partial-work.md) |
| The agreed periods as named settings, also the periods in working days | Setting | The same period is a literal in many workflows, and some workflows change it |

### [Do work in parallel](../best-practices/parallel-work.md)

| Building block | Kind | You need it when |
|---|---|---|
| Connector activities that are safe to run next to each other: no shared data, one result for each call | Connector activity | Two paths that call the same system get each other's results |
| Connector activities that run their call in the background, so that a slow call does not delay the other paths | Connector activity | The diagram has parallel paths, but the calls still take the sum of their durations |
| Activities that return their result and do not write workflow variables themselves | Activity | A script after the join repairs a variable that two paths wrote, or the validation cannot see a write |
| A limit for each connection on calls at the same time, where the other system needs one | Host setting | Parallel paths and parallel runs overload another system |
| One activity that updates a counter or a balance in the system that owns it | Connector activity | Several paths update a shared total in a workflow variable |

### [Keep a process alive for days or months](../best-practices/long-running-process.md)

| Building block | Kind | You need it when |
|---|---|---|
| Activities that stay compatible within a major version: no removed input, no changed meaning | Activity | After a release, old runs fault with "unknown input" or "unknown activity". See [Keep the contracts a workflow depends on stable](../best-practices/keep-contracts-stable.md) |
| Activities that pass the [operation key](../glossary.md#operation-key) to the other system on every write | Connector activity | After a crash, the step sends a letter twice. See [Survive a repeated request](../best-practices/repeat-safely.md) |
| A host default for the persistence mode that fits the organisation | Host setting | Workflows whose workflow engineer chose nothing get a mode that does not fit them |
| A view or report of open runs by age and by step | Report | Nobody can say how many runs are open, or how old the oldest is |
| A store for large content, with activities that take and return references | Connector activity | The data of a run grows with every step. See [Keep large and sensitive values safe](../best-practices/payloads.md) |
