---
id: review-checklist
title: Review checklist
---

# Review checklist

Use this list to review a workflow before it is published. It collects the checks of every page in this guide. Each check is a statement that is true when the practice is followed. A check that fails links back to the page that explains what to do.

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
- a reusable activity that contains one call and no decision.

## Before you draw

### [Scope a process before you draw it](scope-a-process.md)

- [ ] The description names the start event, the business result, the other ends and what is outside.
- [ ] The workflow has one owner, recorded as a tag and in the description.
- [ ] The main path can be pointed out in the diagram, from the start to the result.
- [ ] Every exception in the diagram is on the list agreed with the owner.
- [ ] Every step of the main path is marked automatic, assisted or by a person.
- [ ] A case the rules do not cover goes to a person and does not fail.
- [ ] Work that passes to another owner is another process.
- [ ] The workflow holds a procedure: an order of steps with a decision, a wait or a result that can fail halfway.

### [Draw a diagram people can read](readable-diagram.md)

- [ ] Every step is named as a verb and an object, in the words of the business.
- [ ] Every decision is named as a question and every branch as an answer.
- [ ] The diagram has one start, and every end is named after a business result.
- [ ] The main path can be followed in one direction without turning back.
- [ ] The diagram has at most 50 boxes, and a reason is recorded when it has more than 15.
- [ ] No box only moves data.
- [ ] Blocks are at most two deep, and reusable activities at most three deep.
- [ ] One thing has one name across the diagrams of the process.
- [ ] A domain expert has read the diagram and confirmed that it is the procedure.

## Entering and leaving

### [Offer a process over HTTP](expose-http-api.md)

- [ ] The endpoint workflow contains no business decision other than "is the request valid".
- [ ] The process behind the endpoint can be started without HTTP.
- [ ] A workflow has at most one trigger in its diagram.
- [ ] Every Write HTTP Response is a business answer; none answers for a technical failure.
- [ ] No response has a status that disagrees with its body.
- [ ] A process that waits or runs long is dispatched and answered with 202.
- [ ] No workflow reads a token to find out who calls.
- [ ] No endpoint workflow only reads data and returns it.

### [Validate input and report errors](validate-input.md)

- [ ] Data that enters from outside passes one validation activity before any other step uses it.
- [ ] The validation activity has the outcomes Valid and Invalid, and both are connected.
- [ ] Invalid is answered with a business answer that carries all findings.
- [ ] No schema text is in an activity input or a variable.
- [ ] No workflow behind the edge validates the same data again.
- [ ] Inputs of workflows and reusable activities are typed, and Required where needed.
- [ ] No script builds or rewrites the list of findings.

### [Report the result to whoever started the process](notify-the-caller.md)

- [ ] Every process that answers "accepted" has a report step.
- [ ] Every business ending of the process leads to the report step.
- [ ] The Faulted, Cancelled and DispatchFailed outcomes of the dispatched process lead to the report step.
- [ ] No step that can fail or reject comes after the report step.
- [ ] Every outcome of the report step is connected, and "Not delivered" has an owner.
- [ ] The acceptance and the result carry the same reference.
- [ ] Every call-back leaves a delivery record.

## Access

### [Control who may start, act, see and change](control-access.md)

- [ ] Every endpoint has Authorize on and a policy, or is on the list of public endpoints with a reason.
- [ ] No endpoint has a policy while Authorize is off.
- [ ] Every policy is a permission from the agreed list or a named policy the .NET engineer provided.
- [ ] Every permission is named `resource:verb` in business words, with no operation, customer or environment in it.
- [ ] An endpoint that starts or changes something does not share a permission with endpoints that only read.
- [ ] No test, mock or tooling endpoint is in a workflow that goes to production.
- [ ] Every user task has a group or an assignee from the access matrix.
- [ ] No condition or script tests a role, a group or a permission.
- [ ] The right to publish is held by fewer people than the right to change.

### [Use the caller's identity in the process](caller-identity.md)

- [ ] The workflow declares each caller fact it uses as a typed input with a business name.
- [ ] No input, variable or expression holds a token, a claim set or request headers.
- [ ] No workflow branches on a role, a scope or a group; those are checked by the endpoint's policy.
- [ ] Every caller fact is set by the entry point and cannot be set from the request body.
- [ ] Every rule that depends on the caller is an If or a decision table labelled as a question.
- [ ] A caller who is not allowed gets a business answer through a declared outcome.
- [ ] No condition contains the name of a calling party.
- [ ] Calls to other systems use the process's connection, not the caller's credentials.
- [ ] A process that a schedule or an event starts has a named party of its own.

## Working with other systems

### [Call another system](call-a-system.md)

- [ ] No credential, token or key is in a variable, an input, a header or an address.
- [ ] Every Send HTTP Request has a connection, a timeout and connected failure outcomes.
- [ ] No reusable workflow exists only to wrap one call.
- [ ] No script builds an address from configuration.
- [ ] Every call to another system that occurs twice is an activity.

### [Map data between shapes](transform-data.md)

- [ ] Inputs and outputs of workflows and reusable activities are typed; free-form types are the exception and have a reason.
- [ ] No step exists only to copy a field into a variable.
- [ ] No script serializes and parses a value to copy it.
- [ ] No loop exists only to build a list.
- [ ] No function body occurs in more than one script.
- [ ] A mapping between two messages is one activity, and the mapping is referenced by name.
- [ ] No step repairs the result of the step before it.
- [ ] Every Run JavaScript step has a name that says what it produces.

### [Start work in another domain and learn the result](hand-off-between-domains.md)

- [ ] Every hand-off has a named request with typed inputs and outputs, owned by the receiving domain.
- [ ] Every hand-off has a path for each answer, and the caller cannot end before it has the answer.
- [ ] Every Dispatch Workflow that does not wait is followed by a wait for the result, or has a stated reason why the result does not matter.
- [ ] Every Event that waits for a result has a correlation id.
- [ ] No workflow calls an address of its own host.
- [ ] No correlation id is passed as an input.
- [ ] No workflow builds the internal message of another domain.

## Deciding

### [Make a business decision](decide.md)

- [ ] Every decision is labelled as a question and every branch as an answer.
- [ ] No branch condition tests a raw code where a named answer exists.
- [ ] No script returns only true or false to feed a decision.
- [ ] Every rule set with more than one input is a decision table or a decision activity.
- [ ] Every decision table has saved test cases that include its boundary values.
- [ ] Every Evaluate Decision has its NoMatch and Refused outcomes connected.
- [ ] The same business question is answered in one place.

### [Vary behaviour per product or party](vary-per-product.md)

- [ ] Every product has one identifier, and no condition or script contains a product name as text.
- [ ] The product is looked up in one step per process, and an unknown product has its own path.
- [ ] No two workflows differ only in constants.
- [ ] Every workflow that exists per product has a note that states how its procedure differs.
- [ ] Every Dispatch Workflow with a computed target takes the id from the product table and not from the request.
- [ ] All variants that one computed target can start have the same inputs and outputs.
- [ ] Every workflow id in the product table is published in every environment that uses the table.

## Structure

### [Build a process from sub-processes](compose.md)

- [ ] Every reusable activity has a business name, typed inputs and outputs, and declared outcomes.
- [ ] No reusable activity exists only to wrap one technical step.
- [ ] No input or output of a reusable activity carries the whole request where a few values are used.
- [ ] Every declared output is set on every path that completes, in one way.
- [ ] Every outcome of every reusable activity and every Dispatch Workflow is connected.
- [ ] Every Dispatch Workflow has a stated reason for a separate run: own trigger, own life, other owner or one run per item.
- [ ] Every level of nesting has a name a domain expert recognises.
- [ ] Callers are moved to a new version through an upgrade plan, and the changed workflows are published.

### [Keep process context through the steps](carry-context.md)

- [ ] No input or output of a reusable activity is a context object that the body only partly uses.
- [ ] No correlation id or run id is stored in a variable or passed as an input.
- [ ] Every variable has a type more specific than a generic object, or a stated reason.
- [ ] Every variable is read by at least one step after the step that writes it.
- [ ] No two parallel branches write the same variable.
- [ ] No step exists only to update a status or progress value.
- [ ] No script merges a returned object into a larger one.

### [Use configuration, constants and feature flags](configuration.md)

- [ ] No script parses a settings object or searches a list for a key.
- [ ] Every setting a workflow uses is read through a named function or declared as an input.
- [ ] No variable default holds an address, an id of another workflow, a tenant id or a party id.
- [ ] Values with a fixed set of choices are chosen from a pick list.
- [ ] Every feature flag that changes the process is a branch with a business question as its label.
- [ ] No setting that a script can read holds a secret.
- [ ] The workflow can move to another environment without a change to its definition.

### [Handle large or sensitive values](payloads.md)

- [ ] No variable holds a document, a file or a full answer that only one step uses.
- [ ] Documents are passed between workflows as references.
- [ ] No variable, input, header, address or script holds a credential, a token or a key.
- [ ] Every credential is a secret binding or comes from a connection.
- [ ] Inputs that take personal data are marked sensitive by their activity.
- [ ] Personal data in variables is limited to what a later decision or step reads.
- [ ] Upload limits are set on every endpoint that takes files.

## When things go wrong

### [Tell failure from rejection](fail-and-reject.md)

- [ ] No outcome is named Fail, Failed or Error next to business outcomes.
- [ ] Every declared outcome is reached by at least one Complete, and every outcome is connected by the caller.
- [ ] Every Fault has a code and a category from the published list.
- [ ] No decision tests a success flag or a status code that an activity returned.
- [ ] The workflow's incident strategy is chosen on purpose and the reason is in its description.
- [ ] Writes to other systems that a later failure must undo are in a compensation scope.
- [ ] No response is written by hand for a technical failure.

### [Undo partial work](undo-partial-work.md)

- [ ] Every group of writes that must succeed or fail together is in one compensation scope.
- [ ] Every step except the last has a compensation, or a stated reason why it has none.
- [ ] Both outcomes of every scope are connected.
- [ ] No undo is drawn by hand outside a scope.
- [ ] Every reusable activity that writes has its own scope.
- [ ] Steps that cannot be undone come last.

### [Protect an entity from concurrent change](protect-an-entity.md)

- [ ] A reservation is used only where a check on write is not enough.
- [ ] Every Reserve has both outcomes connected.
- [ ] Every reservation has an expiry that matches the duration of the work.
- [ ] The work between reserve and release is in a compensation scope, with Release as the undo of the first step and as the last step.
- [ ] Release appears nowhere outside that scope.
- [ ] Nothing waits for a person or another party while a reservation is held.

### [Survive a repeated request](repeat-safely.md)

- [ ] Every start by another system or application carries an idempotency key, and the caller repeats the key on a retry.
- [ ] Every process that creates something has a business check with a drawn path for "already registered".
- [ ] No "already done" situation ends in a fault.
- [ ] Every activity that writes to another system uses the operation key.
- [ ] Every import step checks what was imported before and has an outcome for it.
- [ ] No workflow that is started with a key has the persistence mode Ephemeral.

## Volume and people

### [Run a job over many items](process-many-items.md)

- [ ] The per-item workflow can be started for one item without the job.
- [ ] No two job workflows differ only in a name, a key or a schedule.
- [ ] No schedule and no enabled flag is read in a script or a condition.
- [ ] No schedule lies in the far future to keep a job off.
- [ ] No script in a job workflow handles paging.
- [ ] Every Bulk Dispatch Workflows receives at most 1,000 items.
- [ ] No slot of a Bulk Dispatch Workflows writes a variable that is declared outside it.
- [ ] Every job workflow ends with a summary step and reports it.
- [ ] A second start of a job that is still running ends on a drawn path.

### [Hand a case to a person and continue](people-in-the-process.md)

- [ ] Every point where a person decides is a Create User Task in the process that needs the decision.
- [ ] Every action of every task is connected to a path.
- [ ] Every task title names the case.
- [ ] No process ends where it waits for a person and continues as a new request.
- [ ] Every four-eyes approval is two tasks, and the rule that the persons differ is not a script.
- [ ] No task carries a document or a file by value.
- [ ] The decision whether a person is needed is a decision in the diagram or a decision table.
- [ ] Every decision and every Switch has a connected path for the case that no rule covers, and that path leads to a task for a person or to a business result.

## Keeping track

### [Leave a business audit trail](audit-trail.md)

- [ ] Every business event on the organisation's list has a recording step on every path where it can happen.
- [ ] Every recorded decision includes the rule set, its version and the reasons.
- [ ] No step exists only to note that another step ran.
- [ ] No variable holds a status object that is updated by more than one step.
- [ ] No Log message contains personal data, a secret or a whole request.
- [ ] No fact that must be kept is recorded only with Log.
- [ ] Every recording activity uses the operation key.

### [Measure the process](measure-the-process.md)

- [ ] Every measure is written down with the question it answers and its owner.
- [ ] Every milestone the owner wants timed is one named step, block or reusable activity.
- [ ] Every wait is a step of its own.
- [ ] Every path ends with a recording step that writes the business result and, for a rejection, a reason from a fixed list.
- [ ] The run carries the business key as its correlation id.
- [ ] No variable holds a counter or a timestamp that exists only for reporting.
- [ ] Business measures are counted from business records, not from run status.
- [ ] The period the owner reports on is covered by the retention of the data behind it.

### [Test a workflow and stand in for its surroundings](test-and-mock.md)

- [ ] No workflow in the production set has a name or a route that marks it as a test or a mock.
- [ ] No production workflow has an input, variable or branch that exists for testing.
- [ ] Every system a workflow calls is reached through a named connection that exists in the test environment.
- [ ] Every decision table has saved test cases.
- [ ] Every connector activity has unit tests.
- [ ] Every process has a scenario for the main path, for each rejection, for each deadline and for each failure a step can report.
- [ ] Every end and every connected outcome of the workflow is reached by at least one scenario.
- [ ] The scenarios run in the pipeline before a version is published to production.
- [ ] No scenario waits for a real deadline period, and none calls a production system.
- [ ] No endpoint runs a part of a process outside the normal entry.

## Running and changing

### [Operate and recover runs](operate-and-recover.md)

- [ ] No loop in the diagram exists only to try a failed call again.
- [ ] No path in the diagram exists only to report a technical failure to operations.
- [ ] The incident strategy is chosen on purpose and the reason is in the description.
- [ ] Every Send HTTP Request has a Timeout that the business agreed, or uses the default on purpose.
- [ ] Timeout and Failed outcomes lead to a business path or to a Fault, never to a normal end.
- [ ] Every step that writes to another system is safe to repeat.
- [ ] The description names the team that owns the workflow's incidents.
- [ ] Every fault code the workflow can raise has a runbook entry.
- [ ] An alert exists for faulted runs, open incidents and parked runs.
- [ ] Operations holds `workflows/runtime:manage` and does not hold the right to publish.

### [Change a process that has runs in flight](change-a-running-process.md)

- [ ] Every change in the release is marked compatible or breaking.
- [ ] The release note says what happens to runs in flight and who decided it.
- [ ] Every workflow that uses a changed reusable activity or decision table is either published again or left on the old version on purpose.
- [ ] No Evaluate Decision is expected to follow a new table version without a new publication of its workflow.
- [ ] Every workflow started by a computed Dispatch Workflow target keeps its inputs compatible.
- [ ] No input, output or outcome is removed or renamed without a new major version.
- [ ] New fields in an HTTP request are optional, or the change has its own route.
- [ ] Everything an older published version uses stays available while runs of that version exist.
- [ ] Definitions and decision tables in production come from source control through the pipeline.
- [ ] Connections and settings have the same names in every environment.

## Waiting, time and parallel work

### [Wait for something outside the workflow](wait-for-an-event.md)

- [ ] No loop exists whose body is a delay followed by a check on another system.
- [ ] Every Event that waits has a fixed name and a correlation id, and Start new workflows is off.
- [ ] Every Publish Event that answers one case has the same correlation id as the wait for that case.
- [ ] No event name contains a business key.
- [ ] Every waiting HTTP Endpoint has a path parameter that is filled from Route values.
- [ ] Every wait has a deadline path, and that path asks for the state before it treats the answer as missing.
- [ ] Where the other party can answer at once, the wait starts on a path beside the request, not after it.
- [ ] Event payloads carry identifiers and results, not documents.

### [Act when something takes too long](deadlines.md)

- [ ] Every wait for an event, a call-back or a person has a deadline path with a Delay.
- [ ] Every deadline path reminds, escalates or ends in a business result. None ends in a fault or in "notify operations".
- [ ] The path after the wait checks whether the deadline has passed, and the path after the Delay checks whether the answer arrived.
- [ ] Each of the two paths writes its own variable.
- [ ] The steps that change the entity on either path have a connected outcome for "the other side was first".
- [ ] An escalation leaves the wait or the task open.
- [ ] Every Send HTTP Request has a Timeout and a connected Timeout outcome.
- [ ] No loop counts time.
- [ ] The duration of every deadline is named in the description of the step, with the business rule it comes from.

### [Do work in parallel](parallel-work.md)

- [ ] No branch reads a variable that another branch of the same split writes.
- [ ] No two branches write the same variable; the draft shows no warning about writes without a defined order, and a run shows no overwritten write.
- [ ] Every branch of a split reaches the same join, or ends on purpose.
- [ ] The results are combined in one step after the join.
- [ ] A business answer of a branch is an outcome or a result, not a fault.
- [ ] No split has one branch per item of a list.

### [Keep a process alive for days or months](long-running-process.md)

- [ ] Every wait has a deadline path.
- [ ] The persistence mode is chosen on purpose and is not Ephemeral.
- [ ] No variable holds a document, a file or a complete record of another system.
- [ ] Values that can change are read again after every wait.
- [ ] Nothing is reserved while the run waits.
- [ ] The description says why the persistence mode was chosen.
- [ ] For every change of the process, the treatment of runs in flight is decided before publication.
