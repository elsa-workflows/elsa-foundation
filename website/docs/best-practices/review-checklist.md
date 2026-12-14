# Review checklist

Use this list to review a workflow before you publish it. Also use it to find the problems in workflows that already exist. The list collects the checks of every page in this guide. Each check is a statement that is true when the workflow follows the practice. Each check links back to the page that tells what to do when the check fails.

You do not need every section for every workflow. Start with the five checks below. Then use the sections that match what the workflow does.

## Five checks for every workflow

- [ ] A person who knows the business can read the diagram and recognise the procedure. The number of steps is close to the number of steps that the business names.
- [ ] The label of every decision is a question, and the label of every branch is an answer.
- [ ] No step exists only to see whether the previous step worked.
- [ ] The workflow contains no credential, address or identifier of another workflow as text.
- [ ] No script does work that a domain expert needs to read.

## Checks a tool can apply

Some checks need no judgement. A script that reads the definitions can find:

- an outcome that a reusable activity declares and that no path ever completes with;
- an outcome that a caller leaves unconnected;
- a script that reads a variable the workflow does not declare;
- a response whose status contradicts its body;
- a variable whose name or default value looks like a credential;
- the same script, or the same call with the same settings, in more than one workflow;
- a reusable activity that contains one call and no decision;
- a step whose name is the name of its activity type, or two steps in one diagram with the same name;
- an **If** or **Switch** whose name does not end with a question mark, or a branch named "True", "False", "Default" or a bare code;
- an end, or an outcome of an activity or reusable activity you build or draw, named "Done", "End", "OK", "Fail" or "Error";
- a diagram with more than one start, or with more than 50 steps;
- a chain of reusable activities under a workflow deeper than three;
- a name that contains the name of a system, a table or a technical type.

[Draw a diagram people can read](readable-diagram.md) explains the diagram rules in this list.

## Before you draw

### [Scope a process before you draw it](scope-a-process.md)

- [ ] The description names the start event.
- [ ] The description names the business result.
- [ ] The description names the other ends.
- [ ] The description names what is outside.
- [ ] The description names one owner.
- [ ] The workflow has an owner tag whose value is one of the controlled values of that tag in Studio.
- [ ] You can show the main path in the diagram, from the start to the result.
- [ ] Every exception in the diagram is on the list of exceptions in the description of the workflow.
- [ ] The description of every step of the main path marks the step as automatic, assisted or by a person.
- [ ] A case the rules do not cover goes to a person and does not fail.
- [ ] Work that passes to another owner is another process.
- [ ] The workflow holds a procedure: an order of steps with a decision, a wait or a result that can fail halfway.
- [ ] The workflow has more than one step.

### [Draw a diagram people can read](readable-diagram.md)

- [ ] Every step is named as a verb and an object, in the words of the business.
- [ ] No step carries the name of its activity type.
- [ ] Every decision is named as a question.
- [ ] Every path of a decision is named as an answer.
- [ ] The diagram has one start.
- [ ] Every end is named after a business result.
- [ ] No outcome of your own activity or reusable activity has the name "Done", "End", "OK", "Fail" or "Error".
- [ ] You can follow the main path in one direction, and it does not go back.
- [ ] The diagram has at most 50 steps.
- [ ] If the diagram has more than 15 steps, the description of the workflow gives a reason.
- [ ] No step only moves data.
- [ ] Blocks are at most two deep.
- [ ] Reusable activities are at most three deep.
- [ ] No reusable activity contains only one step.
- [ ] One thing has one name across the diagrams of the process.
- [ ] The description of the workflow names the domain expert who read the diagram and confirmed that it is the procedure.

## Entering and leaving

### [Offer a process over HTTP](expose-http-api.md)

- [ ] The endpoint workflow contains no business decision other than "is the request valid".
- [ ] The process behind the endpoint is a reusable activity or a workflow of its own.
- [ ] A workflow has at most one trigger in its diagram.
- [ ] No process exists twice, once behind an endpoint and once for a schedule.
- [ ] Every Write HTTP Response is a business answer.
- [ ] No Write HTTP Response answers for a technical failure.
- [ ] No response has a status that disagrees with its body.
- [ ] Every Write HTTP Response builds its body and headers with the shared answer shape.
- [ ] Dispatch Workflow starts every process that waits for a person, an event or a date.
- [ ] Every endpoint that dispatches its process answers 202 with a reference.
- [ ] No workflow reads a token to know who calls.
- [ ] No endpoint workflow only reads data and returns it.

### [Validate input and report errors](validate-input.md)

- [ ] Data that enters from outside passes one validation activity before any other step uses it.
- [ ] The validation activity has the outcomes Valid and Invalid.
- [ ] Both outcomes of the validation activity are connected.
- [ ] The workflow answers Invalid with a business answer that carries all findings.
- [ ] No request that is not valid gets a server error as its answer.
- [ ] No schema text is in an activity input or a variable.
- [ ] No workflow behind the edge validates the same data again.
- [ ] No copy of a workflow exists without its validation.
- [ ] No validation runs in a loop over items that collects findings in a variable.
- [ ] Inputs of workflows and reusable activities are typed.
- [ ] Every input that the process cannot run without has the Required mark.
- [ ] No script builds or rewrites the list of findings.

### [Report the result to whoever started the process](notify-the-caller.md)

- [ ] Every process that answers "accepted" has a report step.
- [ ] Every business end of the process leads to the report step.
- [ ] The Faulted outcome of the dispatched process leads to the report step.
- [ ] The Cancelled outcome of the dispatched process leads to the report step.
- [ ] The Faulted and Cancelled outcomes of the dispatched process lead to the report step.
- [ ] No path for a failure comes after a single step.
- [ ] The diagram shows "Could not be handled" once, in the outer workflow.
- [ ] No step that can fail or reject comes after the report step.
- [ ] Every outcome of the report step is connected.
- [ ] The "Not delivered" path ends at a user task or at a later attempt.
- [ ] The acceptance and the result carry the same reference.
- [ ] Every call-back leaves a delivery record.
- [ ] No script selects the address or message format of a recipient.

## Access

### [Control who may start, act, see and change](control-access.md)

- [ ] Every endpoint not on the list of public endpoints has Authorize on.
- [ ] Every endpoint with Authorize on has a Policy.
- [ ] No endpoint has a Policy while Authorize is off.
- [ ] Every endpoint with Authorize off is on the list of public endpoints, with a reason.
- [ ] Every Policy is a permission registered with the host or a named policy registered with the host.
- [ ] Every permission is named `resource:verb` in business words.
- [ ] No permission or policy name contains an operation, a customer or an environment.
- [ ] An endpoint that starts or changes something does not share a permission with endpoints that only read.
- [ ] No test, mock or tool endpoint is in a workflow that goes to production.
- [ ] Every user task has a group or an assignee.
- [ ] No condition or script tests a role, a group or a permission.
- [ ] Fewer people hold the right to publish than the right to change.

### [Use the caller's identity in the process](caller-identity.md)

- [ ] The workflow declares each caller fact that it uses as a typed input with a business name.
- [ ] No input has the name token, claims, user or headers.
- [ ] No input, variable or expression holds a token, a claim set or request headers.
- [ ] No script searches for a claim by its name.
- [ ] No workflow selects a path by a role, a scope or a group.
- [ ] No mapping takes a caller fact from the request body.
- [ ] Every rule that depends on the caller is an If or a decision table with a question as its label.
- [ ] A caller who is not allowed gets a business answer through a declared outcome.
- [ ] No condition contains the name of a calling party.
- [ ] Calls to other systems use the connection of the process, not the credentials of the caller.
- [ ] A process that a schedule or an event starts has a named party of its own.

## Working with other systems

### [Call another system](call-a-system.md)

- [ ] No variable contains a credential, a token or a key.
- [ ] No input, header or address contains a credential, a token or a key.
- [ ] Each Send HTTP Request has a connection.
- [ ] Each Send HTTP Request has a Timeout, or its step description says that the default timeout of 60 seconds is correct.
- [ ] On each Send HTTP Request, the Failed, Timeout and Unmatched status code outcomes go to a next step.
- [ ] No reusable activity contains only one call and nothing more.
- [ ] No script makes an address from configuration.
- [ ] No two workflows contain a Send HTTP Request with the same connection and the same address.
- [ ] No step after a call reads a field of the result to know if the call was successful.

### [Map data between shapes](transform-data.md)

- [ ] Every input and output of a workflow or reusable activity has a type.
- [ ] Every input, output or variable with a free-form type has a description that says why.
- [ ] No step exists only to copy a field into a variable.
- [ ] No script serializes and parses a value to copy it.
- [ ] No loop exists only to build a list.
- [ ] No function body appears in more than one script.
- [ ] Every mapping between two messages is one mapping activity.
- [ ] Every mapping activity selects its mapping by name.
- [ ] No step repairs the result of the step before it.
- [ ] No step name starts with "Fix", "Convert" or "Temp".
- [ ] Every Run JavaScript step has a name that says what it produces.
- [ ] No Run JavaScript body reads or writes a workflow variable.
- [ ] The workflow has fewer Set Variable and Run JavaScript steps than business steps.

### [Start work in another domain and learn the result](hand-off-between-domains.md)

- [ ] Every hand-off has a named request with typed inputs and outputs. The receiving domain owns it.
- [ ] Every hand-off has a path for each answer.
- [ ] No path of the caller reports its result before the answer of the hand-off arrives.
- [ ] Every Dispatch Workflow that does not wait has a later wait for the result, or a description that says why the result does not matter.
- [ ] A later step reads every captured result of a Dispatch Workflow.
- [ ] Every Event that waits for a result has a correlation id.
- [ ] No workflow calls an address of its own host.
- [ ] No step passes a correlation id as an input.
- [ ] No workflow builds the internal message of another domain.

## Deciding

### [Make a business decision](decide.md)

- [ ] Every decision has a question as its label.
- [ ] Every path of a decision has an answer as its label.
- [ ] No condition on a path tests a raw code where a named answer exists.
- [ ] No condition on a path has more than one comparison.
- [ ] No script returns only true or false to feed a decision.
- [ ] Every rule set with more than one input is a decision table or a decision activity.
- [ ] Every decision table has saved test cases.
- [ ] The saved test cases of every decision table include its boundary values.
- [ ] Every Evaluate Decision has its NoMatch outcome connected.
- [ ] Every Evaluate Decision has its Refused outcome connected.
- [ ] No list of case values appears in more than one Switch.
- [ ] Only one place answers each business question.

### [Vary behaviour per product or party](vary-per-product.md)

- [ ] No condition or script contains a product name as text.
- [ ] Every activity input that takes a product offers a pick list.
- [ ] Each process finds the product in one step.
- [ ] The product lookup has its own path for an unknown product.
- [ ] No Switch on the product appears in more than one workflow.
- [ ] No two workflows differ only in constants.
- [ ] Every workflow that exists per product has a note that states how its procedure differs.
- [ ] Every Dispatch Workflow has a target from the list, or a description that says why the step computes the target.
- [ ] Every Dispatch Workflow with a computed target takes the id from the product table.
- [ ] No Dispatch Workflow computes its target from the request.
- [ ] All variants that one computed target can start have the same inputs and outputs.
- [ ] Every workflow id in the product table is published in every environment that uses the table.

## Structure

### [Build a process from sub-processes](compose.md)

- [ ] Each reusable activity has a business name.
- [ ] Each input and output of a reusable activity has a type more specific than "object".
- [ ] Each reusable activity declares its outcomes.
- [ ] No reusable activity exists only to contain one technical step.
- [ ] No reusable activity gets the same constant from each caller.
- [ ] No input or output of a reusable activity contains the full request where the step uses only a few values.
- [ ] No caller opens the result of a reusable activity through some levels before it uses it.
- [ ] Each declared output is set on each path that completes.
- [ ] No declared output is set both by Set Output and by a mapped variable.
- [ ] The caller connects each outcome of each reusable activity.
- [ ] Each outcome that the wait setting of the step can give is connected.
- [ ] The description of each Dispatch Workflow step names which of the four reasons applies.
- [ ] Each level of nesting has a name that a domain expert knows.
- [ ] No reusable activity only gives its inputs to one other step.
- [ ] No draft that an upgrade plan changed stays unpublished.

### [Keep process context through the steps](carry-context.md)

- [ ] No input or output of a reusable activity is a context object that the body uses only in part.
- [ ] No object is both an input and an output of most reusable activities in a process.
- [ ] No variable contains a correlation id or a run id.
- [ ] No input gives a correlation id or a run id.
- [ ] No script only returns the correlation id or the id of the run.
- [ ] No script makes or splits a correlation id.
- [ ] Each variable has a type more specific than a generic object, or its description says why.
- [ ] At least one step reads each variable after the step that writes it.
- [ ] No two parallel paths write the same variable.
- [ ] No step exists only to change a status or progress value.
- [ ] No script copies an object, changes one field and writes it back.
- [ ] No script merges a returned object into a larger one.

### [Use configuration, constants and feature flags](configuration.md)

- [ ] No script parses a settings object.
- [ ] No script searches a list for a key.
- [ ] A workflow reads each setting that it uses through a named function, or declares the setting as an input.
- [ ] No default of a variable contains an address.
- [ ] No default of a variable contains an id of another workflow, a tenant id or a party id.
- [ ] Each input with a fixed set of choices gets its value from a pick list.
- [ ] Each feature flag that changes the process is a path with a business question as its label.
- [ ] No setting that a script can read contains a secret.
- [ ] Each schedule is set on a trigger, and no script reads it.
- [ ] The description of the workflow lists the settings that it reads.
- [ ] The workflow can move to another environment without a change to its definition.

### [Handle large or sensitive values](payloads.md)

- [ ] No variable contains a document, a file or a full answer that only one step uses.
- [ ] Workflows give documents to each other as references.
- [ ] No variable contains a credential, a token or a key.
- [ ] No input, header or address contains a credential, a token or a key as text.
- [ ] No script contains or makes a credential, a token or a key.
- [ ] Each credential is a secret binding or comes from a connection.
- [ ] Its activity marks each input that takes personal data as sensitive.
- [ ] Variables contain only the personal data that a later decision or step reads.
- [ ] No step gets personal data that it does not use.
- [ ] No process stores the same document at more than one point.
- [ ] Each endpoint that takes files has upload limits.

## When things go wrong

### [Tell failure from rejection](fail-and-reject.md)

- [ ] No reusable activity that you build declares an outcome with the name Fail, Failed or Error next to its business outcomes.
- [ ] Each built-in failure outcome, such as Failed, Timeout and Unmatched status code on Send HTTP Request, connects to a Fault or to the boundary path.
- [ ] No failure path follows a step, except at the boundary of the process.
- [ ] At least one Complete reaches each declared outcome of a reusable activity.
- [ ] The caller connects each declared outcome.
- [ ] Each Fault has a code from the published list.
- [ ] Each Fault has a category from the published list.
- [ ] No decision tests a success flag or a status code that an activity returned.
- [ ] No reusable activity returns an object with a success flag, a status code or a list of failures.
- [ ] The description of the workflow says why it uses its incident strategy.
- [ ] Each write to another system that a later failure must undo is in a compensation scope.
- [ ] Nobody writes a response by hand for a technical failure.
- [ ] No rejection gets a server-failure status as its answer.

### [Undo partial work](undo-partial-work.md)

- [ ] Each group of writes that must all succeed or all fail is in one compensation scope.
- [ ] Each step except the last has a compensation, or its description says why it has none.
- [ ] The two outcomes of each scope are connected.
- [ ] The Compensated path goes to a step with a business name.
- [ ] Nobody draws an undo by hand outside a scope.
- [ ] No two writes in a row each have their own failure path.
- [ ] Each reusable activity that writes has its own scope.
- [ ] No step that nobody can undo comes before a step that can fail.
- [ ] No Fault message asks for manual intervention to remove written data.

### [Protect an entity from concurrent change](protect-an-entity.md)

- [ ] Every Reserve is for an entity whose owning system cannot refuse an outdated write, or for work that is long or touches several systems.
- [ ] Every Reserve has both outcomes connected.
- [ ] Every reservation has an expiry.
- [ ] No reservation has an expiry longer than the upper limit of its activity.
- [ ] The work between reserve and release is in a compensation scope.
- [ ] The first step of that scope has Release as its undo.
- [ ] The last step of that scope is Release.
- [ ] Release is nowhere outside that scope.
- [ ] No step waits for a person or another party while the run holds a reservation.
- [ ] The workflow never reports an "In use" answer to the caller as a server error.

### [Survive a repeated request](repeat-safely.md)

- [ ] The description of the workflow says how each caller sends a request key with a start.
- [ ] Every workflow that creates something has a business check with the outcome **Already registered**.
- [ ] Every **Already registered** outcome is connected to a path.
- [ ] No "already done" situation ends in a fault.
- [ ] Every activity that writes to another system says in its description that it is safe to repeat.
- [ ] Every import step checks what the import read before and has an outcome for it.
- [ ] No workflow that a caller starts with a key has the persistence mode Ephemeral.
- [ ] No workflow makes a new random identifier at the start as the only identity of a request.
- [ ] In the runs, no business key is the correlation id of two runs that both passed **Registered**.

## Volume and people

### [Run a job over many items](process-many-items.md)

- [ ] A person can start the per-item workflow for one item without the job.
- [ ] No two job workflows differ only in a name, a key or a schedule.
- [ ] No script or condition reads a schedule or an enabled flag.
- [ ] No schedule is in the far future to keep a job off.
- [ ] No script in a job workflow moves a page number or a cursor forward.
- [ ] Every Bulk Dispatch Workflows receives at most 1,000 items.
- [ ] No slot of a Bulk Dispatch Workflows writes a variable that is declared outside it.
- [ ] Every Dispatch Workflow that starts an item run sets the business key of the item as its correlation id.
- [ ] Every Dispatch Workflow that starts an item run gives the job reference as an input.
- [ ] Every per-item workflow target comes from the list.
- [ ] Every job workflow ends with a summary step.
- [ ] Every job workflow reports its summary.
- [ ] A second start of a job that still runs ends on a drawn path.
- [ ] No Delay between items makes the job slower.

### [Hand a case to a person and continue](people-in-the-process.md)

- [ ] Every point where a person decides is a Create User Task in the workflow that needs the decision.
- [ ] Every action of every task is connected to a path.
- [ ] Every task title names the case.
- [ ] No workflow ends where it waits for a person and continues as a new request.
- [ ] No workflow starts with a question if the request is a new submission of an earlier one.
- [ ] Every four-eyes approval is two tasks.
- [ ] No script checks that the two persons of a four-eyes approval differ.
- [ ] No task carries a document or a file by value.
- [ ] No task carries a secret.
- [ ] The decision if a person is necessary is a decision in the diagram or a decision table.
- [ ] Every user task has a deadline path with a Delay.
- [ ] Every Switch and every Evaluate Decision has a connected path for the case that no rule covers (**Default** or **NoMatch**).
- [ ] Every path for the case that no rule covers goes to a task for a person or to a business result.

## Keeping track

### [Leave a business audit trail](audit-trail.md)

- [ ] Every business event on the list of the organisation has a recording step on every path where it can happen.
- [ ] Every recording activity uses the operation key.
- [ ] Every recording contains the outcome and the reasons.
- [ ] Every recording names each configurable part that the step used, with its version.
- [ ] A recording step records evidence after each event, not only at the start or the end of a run.
- [ ] No fact that the organisation must keep is in Log only.
- [ ] No step exists only to say that another step ran.
- [ ] No variable holds a status object that more than one step updates.
- [ ] No recording or Log message contains a secret or a full request.
- [ ] No recording or Log message contains personal data that the record does not need.

### [Measure the process](measure-the-process.md)

- [ ] The description of the workflow lists every measure with the question that it answers.
- [ ] The description of the workflow names the owner of every measure.
- [ ] Every milestone that the owner wants to time is one named step, block or reusable activity.
- [ ] Every wait is a step of its own.
- [ ] On every path, the recording of the last business event carries the business result.
- [ ] Every recorded rejection carries a reason from a fixed list.
- [ ] The run carries the business key as its correlation id.
- [ ] No variable holds a counter or a timestamp that exists only for reports.
- [ ] Every business measure on the dashboard of the owner reads business records, not run status.
- [ ] The retention of the host for the data behind each measure covers the period that the owner reports on.

### [Test a workflow and stand in for its surroundings](test-and-mock.md)

- [ ] No workflow in the production set has a name that marks it as a test or a mock.
- [ ] No workflow in the production set has a route that marks it as a test or a mock.
- [ ] No production workflow has an input that exists for tests.
- [ ] No production workflow has a path that turns off a check, a reservation or a write for tests.
- [ ] Each system that a workflow calls is behind a named connection.
- [ ] Each connection that a workflow uses exists in the test environment.
- [ ] Each decision table has saved test cases.
- [ ] Each connector activity that the workflow uses has tests in the pipeline.
- [ ] The test set has a scenario for the main path of each workflow.
- [ ] The test set has a scenario for each rejection, each deadline and each failure that a step can report.
- [ ] The coverage report shows that one scenario or more reaches each end and each connected outcome.
- [ ] The scenarios run in the pipeline before a version is published to production.
- [ ] No scenario waits for a real deadline period.
- [ ] No scenario calls a production system.
- [ ] No endpoint runs a part of a workflow outside the normal start.
- [ ] No production trigger starts a workflow that exists for tests.

## Running and changing

### [Keep the contracts a workflow depends on stable](keep-contracts-stable.md)

- [ ] No step reads a variable of a reusable activity or of another workflow.
- [ ] No step reads a field that the result of the step before it does not declare.
- [ ] Each Dispatch Workflow step takes its target from the list, or the description of the step says why it computes the target.
- [ ] No reusable activity changed an input, output or outcome without a new major version.
- [ ] The description of the workflow lists the settings, script libraries, connections and events that it uses.
- [ ] No setting, script function, connection or event that the workflow uses has changed its meaning under the same name.

### [Change a process that has runs in flight](change-a-running-process.md)

- [ ] The release note marks each change in the release as compatible or breaking.
- [ ] The release note says what happens to runs in flight.
- [ ] The release note names who decided what happens to runs in flight.
- [ ] Each workflow that uses a changed reusable activity is published again, or the release note says why it stays on the old version.
- [ ] Each workflow that uses a changed decision table is published again, or the release note says why it stays on the old version.
- [ ] Each workflow whose decision table changed in the release is published again.
- [ ] Each workflow that a computed Dispatch Workflow target starts keeps its inputs compatible.
- [ ] Nobody removed or renamed an input, output or outcome without a new major version.
- [ ] New fields in an HTTP request are optional, or the change has its own route.
- [ ] Each activity version, connection and setting that an older published version uses stays available while runs of that version exist.
- [ ] Definitions and decision tables in production come from source control through the pipeline.
- [ ] Connections and settings have the same names in each environment.
- [ ] Nobody deleted or cancelled an open run for a release.
- [ ] Each version number means the same content in each environment.

### [Operate and recover runs](operate-and-recover.md)

- [ ] No loop in the diagram exists only to try a failed call again.
- [ ] No path in the diagram exists only to report a technical failure to the operator.
- [ ] No failure path dispatches a workflow whose only job is to report the failure.
- [ ] The description of the workflow gives the reason for its incident strategy.
- [ ] Each Send HTTP Request has a Timeout, or the description of its step says that the business wants the default of 60 seconds.
- [ ] No Timeout outcome goes to a normal end.
- [ ] No Failed outcome goes to a normal end.
- [ ] No run of the workflow completed while a step in it faulted, unless the workflow uses Continue with incidents.
- [ ] Each step that writes to another system is safe to repeat.
- [ ] The description of the workflow names the team that owns its incidents.
- [ ] Each fault code that the workflow can raise has an entry in the runbook.
- [ ] A warning exists for faulted runs.
- [ ] A warning exists for open incidents.
- [ ] A warning exists for parked runs.
- [ ] No faulted run of the workflow is older than the repair period in the description of the workflow.
- [ ] For each faulted or cancelled run of the workflow, nobody started a second run for the same case by hand.
- [ ] The operator holds `workflows/runtime:manage`.
- [ ] The operator does not hold the right to publish.

## Waiting, time and parallel work

### [Wait for something outside the workflow](wait-for-an-event.md)

- [ ] No loop exists whose body is a delay and then a check on another system.
- [ ] Each Event that waits has a fixed name.
- [ ] Each Event that waits has a correlation id.
- [ ] Each Event that waits has Start new workflows off.
- [ ] Each Publish Event that answers one case has the same correlation id as the wait for that case.
- [ ] No event name contains a business key.
- [ ] Each waiting HTTP Endpoint has a path parameter that gets its value from Route values.
- [ ] Each wait has a deadline path.
- [ ] Each deadline path asks for the state before it treats the answer as missing.
- [ ] If the other party can answer immediately, the wait starts on a path next to the request, not after it.
- [ ] Event payloads contain identifiers and results, not documents.
- [ ] No variable holds a full event payload.
- [ ] No workflow runs on a timer only to see if something arrived.
- [ ] No run of the workflow has waited longer than the deadline on its wait.

### [Act when something takes too long](deadlines.md)

- [ ] Every wait for an event, a call-back or a person has a deadline path with a Delay.
- [ ] Every deadline path reminds, escalates or ends in a business result.
- [ ] No deadline path ends in a fault.
- [ ] No deadline path ends in a step whose only job is to notify operations.
- [ ] The path after the wait checks whether the deadline has passed.
- [ ] The path after the Delay checks whether the answer arrived.
- [ ] Each of the two paths writes its own variable.
- [ ] The steps that change the entity on either path have a connected outcome for "the other side was first".
- [ ] No escalation path ends the wait or the task.
- [ ] Every Send HTTP Request has a Timeout.
- [ ] Every Send HTTP Request has a connected Timeout outcome.
- [ ] No loop counts time.
- [ ] No separate scheduled workflow searches for stuck runs and ends them.
- [ ] The description of every Delay names its duration and the business rule it comes from.
- [ ] No Delay duration that the business may change is typed as a literal.
- [ ] No run of the workflow has waited longer than its longest deadline.

### [Do work in parallel](parallel-work.md)

- [ ] No path reads a variable that another path of the same split writes.
- [ ] No two paths write the same variable.
- [ ] The draft shows no warning about writes without a defined order.
- [ ] No run of the workflow shows a write that overwrote another path.
- [ ] Every path of a split reaches the same join, or ends on purpose.
- [ ] One step after the join combines the results.
- [ ] No step after the join only repairs a variable that two paths wrote.
- [ ] A business answer of a path is an outcome or a result, not a fault.
- [ ] No path contains a step whose only job is to wait for another path.
- [ ] No split has one path per item of a list.

### [Keep a process alive for days or months](long-running-process.md)

- [ ] Every wait has a deadline path.
- [ ] The persistence mode is not Ephemeral.
- [ ] The description of the workflow gives the reason for the persistence mode.
- [ ] No variable holds a document, a file or a complete record of another system.
- [ ] After every wait, the workflow reads again the values that can change.
- [ ] The run holds no reservation while it waits.
- [ ] No run is older than the longest duration that the deadlines of the workflow allow.
- [ ] Nobody started a second run for a case whose first run stopped on a fault.
- [ ] For every change of the process, the release note says what happens to runs in flight.
