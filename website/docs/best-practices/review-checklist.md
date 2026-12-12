# Review checklist

Use this list to review a workflow before it is published, and to find the faults in workflows that already exist. It collects the checks of every page in this guide. Each check is a statement that is true when the practice is followed. A check that fails links back to the page that explains what to do.

You do not need every section for every workflow. Start with the five checks below, then use the sections that match what the workflow does.

## Five checks for every workflow

- [ ] A person who knows the business can read the diagram and recognise the procedure. The number of boxes is close to the number of steps the business would name.
- [ ] Every decision is labelled as a question and every branch as an answer.
- [ ] No box exists only to find out whether the previous step worked.
- [ ] No credential, address or identifier of another workflow is written as text in the workflow.
- [ ] No script does work that a domain expert needs to read.

## Checks a tool can apply

Some checks need no judgement. A script over the definitions can find:

- an outcome that a reusable activity declares and no path ever completes with;
- an outcome that a caller leaves unconnected;
- a script that reads a variable the workflow does not declare;
- a response whose status contradicts its body;
- a variable whose name or default value looks like a credential;
- the same script, or the same call with the same settings, in more than one workflow;
- a reusable activity that contains one call and no decision;
- a step whose name is the name of its activity type, or two steps in one diagram with the same name;
- an **If** or **Switch** whose name does not end with a question mark, or a branch named "True", "False", "Default" or a bare code;
- an end, or an outcome of an activity or reusable activity you build or draw, named "Done", "End", "OK", "Fail" or "Error";
- a diagram with more than one start, or with more than 50 boxes;
- a chain of reusable activities under a workflow deeper than three;
- a name that contains the name of a system, a table or a technical type.

The list on [Draw a diagram people can read](readable-diagram.md) explains the diagram rules among these.

## Before you draw

### [Scope a process before you draw it](scope-a-process.md)

- [ ] The description names the start event.
- [ ] The description names the business result.
- [ ] The description names the other ends.
- [ ] The description names what is outside.
- [ ] The description names one owner.
- [ ] The workflow has an owner tag whose value is one of the controlled values of that tag in Studio.
- [ ] The main path can be pointed out in the diagram, from the start to the result.
- [ ] Every exception in the diagram is on the list of exceptions in the workflow's description.
- [ ] Every step of the main path is marked automatic, assisted or by a person in its description.
- [ ] A case the rules do not cover goes to a person and does not fail.
- [ ] Work that passes to another owner is another process.
- [ ] The workflow holds a procedure: an order of steps with a decision, a wait or a result that can fail halfway.
- [ ] The workflow has more than one step.

### [Draw a diagram people can read](readable-diagram.md)

- [ ] Every step is named as a verb and an object, in the words of the business.
- [ ] No step carries the name of its activity type.
- [ ] Every decision is named as a question.
- [ ] Every branch of a decision is named as an answer.
- [ ] The diagram has one start.
- [ ] Every end is named after a business result.
- [ ] No outcome of an activity or reusable activity you build or draw is named "Done", "End", "OK", "Fail" or "Error".
- [ ] The main path can be followed in one direction without turning back.
- [ ] The diagram has at most 50 boxes.
- [ ] The workflow's description gives a reason when the diagram has more than 15 boxes.
- [ ] No box only moves data.
- [ ] Blocks are at most two deep.
- [ ] Reusable activities are at most three deep.
- [ ] No reusable activity contains only one step.
- [ ] One thing has one name across the diagrams of the process.
- [ ] The workflow's description names the domain expert who read the diagram and confirmed that it is the procedure.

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
- [ ] A process that waits for a person, an event or a date is started with Dispatch Workflow.
- [ ] Every endpoint that dispatches its process answers 202 with a reference.
- [ ] No workflow reads a token to find out who calls.
- [ ] No endpoint workflow only reads data and returns it.

### [Validate input and report errors](validate-input.md)

- [ ] Data that enters from outside passes one validation activity before any other step uses it.
- [ ] The validation activity has the outcomes Valid and Invalid.
- [ ] Both outcomes of the validation activity are connected.
- [ ] Invalid is answered with a business answer that carries all findings.
- [ ] No request that is not valid is answered with a server error.
- [ ] No schema text is in an activity input or a variable.
- [ ] No workflow behind the edge validates the same data again.
- [ ] No copy of a workflow exists without its validation.
- [ ] No validation runs in a loop over items that collects errors in a variable.
- [ ] Inputs of workflows and reusable activities are typed.
- [ ] Every input without which the process cannot run is marked Required.
- [ ] No script builds or rewrites the list of findings.

### [Report the result to whoever started the process](notify-the-caller.md)

- [ ] Every process that answers "accepted" has a report step.
- [ ] Every business ending of the process leads to the report step.
- [ ] The Faulted outcome of the dispatched process leads to the report step.
- [ ] The Cancelled outcome of the dispatched process leads to the report step.
- [ ] The DispatchFailed outcome of the dispatched process leads to the report step.
- [ ] No path for a failure is drawn after a single step.
- [ ] "Could not be handled" is drawn once, in the outer workflow.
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
- [ ] No test, mock or tooling endpoint is in a workflow that goes to production.
- [ ] Every user task has a group or an assignee.
- [ ] No condition or script tests a role, a group or a permission.
- [ ] The right to publish is held by fewer people than the right to change.

### [Use the caller's identity in the process](caller-identity.md)

- [ ] The workflow declares each caller fact it uses as a typed input with a business name.
- [ ] No input is called token, claims, user or headers.
- [ ] No input, variable or expression holds a token, a claim set or request headers.
- [ ] No script looks for a claim by name.
- [ ] No workflow branches on a role, a scope or a group.
- [ ] No caller fact is mapped from the request body.
- [ ] Every rule that depends on the caller is an If or a decision table labelled as a question.
- [ ] A caller who is not allowed gets a business answer through a declared outcome.
- [ ] No condition contains the name of a calling party.
- [ ] Calls to other systems use the process's connection, not the caller's credentials.
- [ ] A process that a schedule or an event starts has a named party of its own.

## Working with other systems

### [Call another system](call-a-system.md)

- [ ] No variable contains a credential, a token or a key.
- [ ] No input, header or address contains a credential, a token or a key.
- [ ] Each Send HTTP Request has a connection.
- [ ] Each Send HTTP Request has a Timeout, or its step description says that the default timeout of 60 seconds is correct.
- [ ] On each Send HTTP Request, the Failed, Timeout and Unmatched status code outcomes go to a next step.
- [ ] No reusable activity contains only one request and nothing more.
- [ ] No script makes an address from configuration.
- [ ] No two workflows contain a Send HTTP Request with the same connection and the same address.
- [ ] No step after a request reads a field of the result to know if the request was successful.

### [Map data between shapes](transform-data.md)

- [ ] Every input and output of a workflow or reusable activity has a type.
- [ ] Every input, output or variable with a free-form type has a description that says why.
- [ ] No step exists only to copy a field into a variable.
- [ ] No script serializes and parses a value to copy it.
- [ ] No loop exists only to build a list.
- [ ] No function body occurs in more than one script.
- [ ] Every mapping between two messages is one mapping activity.
- [ ] Every mapping activity selects its mapping by name.
- [ ] No step repairs the result of the step before it.
- [ ] No step name starts with "Fix", "Convert" or "Temp".
- [ ] Every Run JavaScript step has a name that says what it produces.
- [ ] No Run JavaScript body reads or writes a workflow variable.
- [ ] The workflow has fewer Set Variable and Run JavaScript steps than business steps.

### [Start work in another domain and learn the result](hand-off-between-domains.md)

- [ ] Every hand-off has a named request with typed inputs and outputs, owned by the receiving domain.
- [ ] Every hand-off has a path for each answer.
- [ ] No path of the caller reports its result before the answer of the hand-off has arrived.
- [ ] Every Dispatch Workflow that does not wait is followed by a wait for the result, or the step's description says why the result does not matter.
- [ ] Every captured result of a Dispatch Workflow is read by a later step.
- [ ] Every Event that waits for a result has a correlation id.
- [ ] No workflow calls an address of its own host.
- [ ] No correlation id is passed as an input.
- [ ] No workflow builds the internal message of another domain.

## Deciding

### [Make a business decision](decide.md)

- [ ] Every decision is labelled as a question.
- [ ] Every branch of a decision is labelled as an answer.
- [ ] No branch condition tests a raw code where a named answer exists.
- [ ] No branch condition has more than one comparison.
- [ ] No script returns only true or false to feed a decision.
- [ ] Every rule set with more than one input is a decision table or a decision activity.
- [ ] Every decision table has saved test cases.
- [ ] The saved test cases of every decision table include its boundary values.
- [ ] Every Evaluate Decision has its NoMatch outcome connected.
- [ ] Every Evaluate Decision has its Refused outcome connected.
- [ ] No list of case values occurs in more than one Switch.
- [ ] The same business question is answered in one place.

### [Vary behaviour per product or party](vary-per-product.md)

- [ ] No condition or script contains a product name as text.
- [ ] Every activity input that takes a product offers a pick list.
- [ ] The product is looked up in one step per process.
- [ ] The product lookup has its own path for an unknown product.
- [ ] No Switch on the product occurs in more than one workflow.
- [ ] No two workflows differ only in constants.
- [ ] Every workflow that exists per product has a note that states how its procedure differs.
- [ ] Every Dispatch Workflow target is picked from the list, or the step's description says why it is computed.
- [ ] Every Dispatch Workflow with a computed target takes the id from the product table.
- [ ] No Dispatch Workflow target is computed from the request.
- [ ] All variants that one computed target can start have the same inputs and outputs.
- [ ] Every workflow id in the product table is published in every environment that uses the table.

## Structure

### [Build a process from sub-processes](compose.md)

- [ ] Every reusable activity has a business name.
- [ ] Every input and output of a reusable activity has a type more specific than "object".
- [ ] Every reusable activity declares its outcomes.
- [ ] No reusable activity exists only to wrap one technical step.
- [ ] No reusable activity receives the same constant from every caller.
- [ ] No input or output of a reusable activity carries the whole request where a few values are used.
- [ ] No caller unwraps the result of a reusable activity through several levels before it uses it.
- [ ] Every declared output is set on every path that completes.
- [ ] No declared output is set both by Set Output and by a mapped variable.
- [ ] Every outcome of every reusable activity is connected by its caller.
- [ ] Every outcome that the step's wait setting can give is connected.
- [ ] Every Dispatch Workflow's description names which of the four reasons applies.
- [ ] Every level of nesting has a name a domain expert recognises.
- [ ] No reusable activity only passes its inputs on to one other step.
- [ ] No draft that an upgrade plan changed is left unpublished.

### [Keep process context through the steps](carry-context.md)

- [ ] No input or output of a reusable activity is a context object that the body only partly uses.
- [ ] No object is both an input and an output of most reusable activities in a process.
- [ ] No correlation id or run id is stored in a variable.
- [ ] No correlation id or run id is passed as an input.
- [ ] No script only returns the correlation id or the id of the run.
- [ ] No script builds or splits a correlation id.
- [ ] Every variable has a type more specific than a generic object, or its description says why.
- [ ] Every variable is read by at least one step after the step that writes it.
- [ ] No two parallel branches write the same variable.
- [ ] No step exists only to update a status or progress value.
- [ ] No script copies an object, changes one field and writes it back.
- [ ] No script merges a returned object into a larger one.

### [Use configuration, constants and feature flags](configuration.md)

- [ ] No script parses a settings object.
- [ ] No script searches a list for a key.
- [ ] Every setting a workflow uses is read through a named function or declared as an input.
- [ ] No variable default holds an address.
- [ ] No variable default holds an id of another workflow, a tenant id or a party id.
- [ ] Every input with a fixed set of choices is chosen from a pick list.
- [ ] Every feature flag that changes the process is a branch with a business question as its label.
- [ ] No setting that a script can read holds a secret.
- [ ] Every schedule is set on a trigger, not read by a script.
- [ ] The workflow's description lists the settings it reads.
- [ ] The workflow can move to another environment without a change to its definition.

### [Handle large or sensitive values](payloads.md)

- [ ] No variable holds a document, a file or a full answer that only one step uses.
- [ ] Documents are passed between workflows as references.
- [ ] No variable holds a credential, a token or a key.
- [ ] No input, header or address holds a credential, a token or a key as text.
- [ ] No script holds or builds a credential, a token or a key.
- [ ] Every credential is a secret binding or comes from a connection.
- [ ] Every input that takes personal data is marked sensitive by its activity.
- [ ] Personal data in variables is limited to what a later decision or step reads.
- [ ] No step receives personal data that it does not use.
- [ ] No document is stored at more than one point of the same process.
- [ ] Every endpoint that takes files has upload limits set.

## When things go wrong

### [Tell failure from rejection](fail-and-reject.md)

- [ ] No reusable activity you build declares an outcome named Fail, Failed or Error next to its business outcomes.
- [ ] Every built-in failure outcome, such as Failed, Timeout and Unmatched status code on Send HTTP Request, is connected to a Fault or to the boundary path.
- [ ] No failure path is drawn after a step except at the boundary of the process.
- [ ] Every declared outcome of a reusable activity is reached by at least one Complete.
- [ ] Every declared outcome is connected by the caller.
- [ ] Every Fault has a code from the published list.
- [ ] Every Fault has a category from the published list.
- [ ] No decision tests a success flag or a status code that an activity returned.
- [ ] No reusable activity returns an object with a success flag, a status code or a list of errors.
- [ ] The workflow's description states why its incident strategy was chosen.
- [ ] Every write to another system that a later failure must undo is in a compensation scope.
- [ ] No response is written by hand for a technical failure.
- [ ] No rejection is answered with a server-error status.

### [Undo partial work](undo-partial-work.md)

- [ ] Every group of writes that must succeed or fail together is in one compensation scope.
- [ ] Every step except the last has a compensation, or its description says why it has none.
- [ ] Both outcomes of every scope are connected.
- [ ] The Compensated path leads to a step with a business name.
- [ ] No undo is drawn by hand outside a scope.
- [ ] No two writes in a row each have their own failure path.
- [ ] Every reusable activity that writes has its own scope.
- [ ] No step that cannot be undone comes before a step that can fail.
- [ ] No Fault message asks for manual intervention to remove written data.

### [Protect an entity from concurrent change](protect-an-entity.md)

- [ ] Every Reserve is for an entity whose owning system cannot refuse an outdated write, or for work that is long or touches several systems.
- [ ] Every Reserve has both outcomes connected.
- [ ] Every reservation has an expiry.
- [ ] No reservation has an expiry longer than the upper limit of its activity.
- [ ] The work between reserve and release is in a compensation scope.
- [ ] The first step of that scope has Release as its undo.
- [ ] The last step of that scope is Release.
- [ ] Release appears nowhere outside that scope.
- [ ] Nothing waits for a person or another party while a reservation is held.
- [ ] No "In use" answer is reported to the caller as a server error.

### [Survive a repeated request](repeat-safely.md)

- [ ] The workflow's description says how each caller sends a request key with a start.
- [ ] Every process that creates something has a business check with the outcome **Already registered**.
- [ ] Every **Already registered** outcome is connected to a path.
- [ ] No "already done" situation ends in a fault.
- [ ] Every activity that writes to another system says in its description that it is safe to repeat.
- [ ] Every import step checks what was imported before and has an outcome for it.
- [ ] No workflow that is started with a key has the persistence mode Ephemeral.
- [ ] No workflow makes a new random identifier at the start as the only identity of a request.
- [ ] In the runs, no business key is the correlation id of two runs that both passed **Registered**.

## Volume and people

### [Run a job over many items](process-many-items.md)

- [ ] The per-item workflow can be started for one item without the job.
- [ ] No two job workflows differ only in a name, a key or a schedule.
- [ ] No schedule and no enabled flag is read in a script or a condition.
- [ ] No schedule lies in the far future to keep a job off.
- [ ] No script in a job workflow handles paging.
- [ ] Every Bulk Dispatch Workflows receives at most 1,000 items.
- [ ] No slot of a Bulk Dispatch Workflows writes a variable that is declared outside it.
- [ ] Every Dispatch Workflow that starts an item run sets the item's business key as its correlation id.
- [ ] Every Dispatch Workflow that starts an item run passes the job reference as an input.
- [ ] Every per-item workflow target is picked from the list.
- [ ] Every job workflow ends with a summary step.
- [ ] Every job workflow reports its summary.
- [ ] A second start of a job that is still running ends on a drawn path.
- [ ] No Delay between items slows the job down.

### [Hand a case to a person and continue](people-in-the-process.md)

- [ ] Every point where a person decides is a Create User Task in the process that needs the decision.
- [ ] Every action of every task is connected to a path.
- [ ] Every task title names the case.
- [ ] No process ends where it waits for a person and continues as a new request.
- [ ] No workflow starts by asking whether the request is a re-submit of an earlier one.
- [ ] Every four-eyes approval is two tasks.
- [ ] No script checks that the two persons of a four-eyes approval differ.
- [ ] No task carries a document or a file by value.
- [ ] No task carries a secret.
- [ ] The decision whether a person is needed is a decision in the diagram or a decision table.
- [ ] Every user task has a deadline path with a Delay.
- [ ] Every Switch and every Evaluate Decision has a connected path for the case that no rule covers (**Default** or **NoMatch**).
- [ ] Every path for the case that no rule covers leads to a task for a person or to a business result.

## Keeping track

### [Leave a business audit trail](audit-trail.md)

- [ ] Every business event on the organisation's list has a recording step on every path where it can happen.
- [ ] Every recording activity uses the operation key.
- [ ] Every recording contains the outcome and the reasons.
- [ ] Every recording names each configurable part the step used, with its version.
- [ ] Evidence is recorded after each event, not only at the start or the end of a run.
- [ ] No fact that must be kept is recorded only with Log.
- [ ] No step exists only to say that another step ran.
- [ ] No variable holds a status object that more than one step updates.
- [ ] No recording or Log message contains a secret or a full request.
- [ ] No recording or Log message contains personal data that the record does not need.

### [Measure the process](measure-the-process.md)

- [ ] The workflow's description lists every measure with the question it answers.
- [ ] The workflow's description names the owner of every measure.
- [ ] Every milestone the owner wants timed is one named step, block or reusable activity.
- [ ] Every wait is a step of its own.
- [ ] On every path, the recording of the last business event carries the business result.
- [ ] Every recorded rejection carries a reason from a fixed list.
- [ ] The run carries the business key as its correlation id.
- [ ] No variable holds a counter or a timestamp that exists only for reporting.
- [ ] Every business measure on the owner's dashboard reads business records, not run status.
- [ ] The host's retention of the data behind each measure covers the period the owner reports on.

### [Test a workflow and stand in for its surroundings](test-and-mock.md)

- [ ] No workflow in the production set has a name that marks it as a test or a mock.
- [ ] No workflow in the production set has a route that marks it as a test or a mock.
- [ ] No production workflow has an input that exists for testing.
- [ ] No production workflow has a branch that turns off a check, a reservation or a write for testing.
- [ ] Every system a workflow calls is reached through a named connection.
- [ ] Every connection a workflow uses exists in the test environment.
- [ ] Every decision table has saved test cases.
- [ ] Every connector activity the workflow uses has tests in the pipeline.
- [ ] The test set has a scenario for the main path of every process.
- [ ] The test set has a scenario for each rejection, each deadline and each failure a step can report.
- [ ] The coverage report shows every end and every connected outcome reached by at least one scenario.
- [ ] The scenarios run in the pipeline before a version is published to production.
- [ ] No scenario waits for a real deadline period.
- [ ] No scenario calls a production system.
- [ ] No endpoint runs a part of a process outside the normal entry.
- [ ] No production trigger starts a workflow that exists for testing.

## Running and changing

### [Keep the contracts a workflow depends on stable](keep-contracts-stable.md)

- [ ] No step reads a variable of a reusable activity or of another workflow.
- [ ] No step reads a field that the result of the step before it does not declare.
- [ ] Every Dispatch Workflow target is picked from the list, or the step's description says why it is computed.
- [ ] No reusable activity changed an input, output or outcome without a new major version.
- [ ] The workflow's description lists the settings, script libraries, connections and events it uses.
- [ ] No setting, script function, connection or event that the workflow uses has changed its meaning under the same name.

### [Change a process that has runs in flight](change-a-running-process.md)

- [ ] Every change in the release is marked compatible or breaking in the release note.
- [ ] The release note says what happens to runs in flight.
- [ ] The release note names who decided what happens to runs in flight.
- [ ] Every workflow that uses a changed reusable activity is published again, or the release note says why it stays on the old version.
- [ ] Every workflow that uses a changed decision table is published again, or the release note says why it stays on the old version.
- [ ] Every workflow whose decision table changed in the release is published again.
- [ ] Every workflow started by a computed Dispatch Workflow target keeps its inputs compatible.
- [ ] No input, output or outcome is removed or renamed without a new major version.
- [ ] New fields in an HTTP request are optional, or the change has its own route.
- [ ] Every activity version, connection and setting that an older published version uses stays available while runs of that version exist.
- [ ] Definitions and decision tables in production come from source control through the pipeline.
- [ ] Connections and settings have the same names in every environment.
- [ ] No open run was deleted or cancelled for a release.
- [ ] Every version number means the same content in every environment.

### [Operate and recover runs](operate-and-recover.md)

- [ ] No loop in the diagram exists only to try a failed call again.
- [ ] No path in the diagram exists only to report a technical failure to operations.
- [ ] No failure path dispatches a workflow whose only job is to report the failure.
- [ ] The workflow's description gives the reason for its incident strategy.
- [ ] Every Send HTTP Request has a Timeout, or its step description says that the default of 60 seconds is meant.
- [ ] No Timeout outcome leads to a normal end.
- [ ] No Failed outcome leads to a normal end.
- [ ] No run of the workflow completed while a step in it faulted, unless the workflow uses Continue with incidents.
- [ ] Every step that writes to another system is safe to repeat.
- [ ] The workflow's description names the team that owns its incidents.
- [ ] Every fault code the workflow can raise has an entry in the runbook.
- [ ] An alert exists for faulted runs.
- [ ] An alert exists for open incidents.
- [ ] An alert exists for parked runs.
- [ ] No faulted run of the workflow is older than the repair period in the workflow's description.
- [ ] No faulted or cancelled run of the workflow is followed by a run for the same case that was started by hand.
- [ ] Operations holds `workflows/runtime:manage`.
- [ ] Operations does not hold the right to publish.

## Waiting, time and parallel work

### [Wait for something outside the workflow](wait-for-an-event.md)

- [ ] No loop exists whose body is a delay followed by a check on another system.
- [ ] Every Event that waits has a fixed name.
- [ ] Every Event that waits has a correlation id.
- [ ] Every Event that waits has Start new workflows off.
- [ ] Every Publish Event that answers one case has the same correlation id as the wait for that case.
- [ ] No event name contains a business key.
- [ ] Every waiting HTTP Endpoint has a path parameter that is filled from Route values.
- [ ] Every wait has a deadline path.
- [ ] Every deadline path asks for the state before it treats the answer as missing.
- [ ] Where the other party can answer at once, the wait starts on a path beside the request, not after it.
- [ ] Event payloads carry identifiers and results, not documents.
- [ ] No variable holds a whole event payload.
- [ ] No workflow runs on a timer only to look whether something arrived.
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

- [ ] No branch reads a variable that another branch of the same split writes.
- [ ] No two branches write the same variable.
- [ ] The draft shows no warning about writes without a defined order.
- [ ] No run of the workflow shows a write that overwrote another branch.
- [ ] Every branch of a split reaches the same join, or ends on purpose.
- [ ] The results are combined in one step after the join.
- [ ] No step after the join only repairs a variable that two branches wrote.
- [ ] A business answer of a branch is an outcome or a result, not a fault.
- [ ] No branch contains a step whose only job is to wait for another branch.
- [ ] No split has one branch per item of a list.

### [Keep a process alive for days or months](long-running-process.md)

- [ ] Every wait has a deadline path.
- [ ] The persistence mode is not Ephemeral.
- [ ] The workflow's description says why the persistence mode was chosen.
- [ ] No variable holds a document, a file or a complete record of another system.
- [ ] Values that can change are read again after every wait.
- [ ] Nothing is reserved while the run waits.
- [ ] No run is older than the longest duration the workflow's deadlines allow.
- [ ] No second run was started for a case whose first run stopped on a fault.
- [ ] For every change of the process, the release note says what happens to runs in flight.
