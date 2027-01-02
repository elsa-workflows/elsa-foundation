# Validate input and report errors

## Problem

A request arrives and something is wrong with it. The birth date is missing. The start date lies in the past. The product code does not exist.

The sender must hear what is wrong, all of it, in one answer. The process must never start on data it cannot use. If each workflow checks in its own way, three workflows check the same request on its way in. The sender gets a different shape of findings per endpoint. And the endpoint reports a request that is not valid as a server error.

## What Elsa 4 does for you

The host does part of the checks before your workflow runs:

- **HTTP Endpoint** refuses a body that it cannot read (400) and a body that is too large (413). It also refuses a content type that it does not read (415).
- On a start through the runtime API, a standalone trigger, a Test Run or **Dispatch Workflow**, the host refuses to start a workflow if a required input is missing or a value has the wrong type. It also refuses the start if the workflow does not declare an input name. It fills the defaults of inputs that the start does not give.
- Publication of a workflow with **Dispatch Workflow** checks the literal inputs that the step gives to a target picked from the list.
- A standalone HTTP trigger that maps a request to inputs answers the same input findings with 400.
- The host refuses to publish an activity whose required input has no value.

These checks are a guard on shape. They report in the words of the host, not in the words that your senders expect. Elsa 4 has no validation activity of its own. You choose the schema language and the rule engine.

## Practice

**Validate once, where the data enters. One activity gives one of two outcomes, Valid or Invalid, and Invalid carries a list of findings.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Receive application] --> B[Validate application]
    B -->|Valid| C[Start the application process]
    B -->|Invalid| D[Answer: not valid, with findings]
```

| What you check | Example | Use |
|---|---|---|
| The shape of the data | "Birth date is a date" | The validation activity, with a schema |
| A business rule | "The applicant is too old for this product" | A decision with an outcome of its own. See [Keep decision rules out of the flow](../best-practices/keep-rules-out-of-the-flow.md) |
| That the process can run | "The policy number is present" | Typed and **Required** inputs on the process |

## Why

- **The sender needs all findings at once.** If an answer names only the first finding, the sender must submit again for each next finding.
- **A second check behind the edge adds nothing.** The edge checked the data before. A second check can only disagree with the first.
- **One shape of findings serves every sender.** Senders can act on "not valid" in the same way at every endpoint.
- **Not valid is not a failure.** If the endpoint answers a request that is not valid with a server error, the sender retries a request that can never succeed.

## Rules

1. **Validate at the edge and nowhere else.** The workflow that receives the data validates it. The workflows behind it declare typed inputs and trust them.
2. **Invalid is a business answer, not a failure.** It is an [outcome](../glossary.md#outcome). The workflow answers it, over HTTP with 400 and the findings. A validation that cannot do its work is a failure and [faults](../glossary.md#fault). For example, it cannot find its schema. See [Separate refusals, exceptions and failures](../best-practices/refusals-exceptions-failures.md).
3. **Findings are a list with one shape.** Each finding says where, which rule, and a text for the sender. All findings come back at once.
4. **Refer to a schema by name.** Keep it in a place where you can version and share it. Never copy it into an activity or a variable. A change to a schema is a change to a contract. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).
5. **Shape and business rules are two things.** For example, "Birth date is a date" is validation. "The applicant is too old for this product" is a decision with an outcome of its own. See [Keep decision rules out of the flow](../best-practices/keep-rules-out-of-the-flow.md).

## In the workflow

1. Put the validation activity directly after the data enters. Put it after **HTTP Endpoint**, after the step that reads a file, or after the step that receives an event.
2. Give it the data. Select the schema by name from the list.
3. Connect **Valid** to the process.
4. Connect **Invalid** to the answer. Over HTTP, use **Write HTTP Response** with status code 400 and with the findings as **Body**. Pass the findings as they are. Do not rebuild them in a script.
5. Do not connect a path for "the validation itself failed". The activity faults, and the endpoint answers for it. See [Offer a process over HTTP](expose-http-api.md).
6. On the process behind the edge, declare each input with a type. If the process cannot run without an input, mark it **Required**. Do not validate again there.
7. If you must validate a list of items, validate the list in one step. Do not use a loop that collects findings in a variable.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A validation activity, such as "Validate application" or one general "Validate against schema", with the outcomes Valid and Invalid and a typed list of findings | Activity | A validation takes several steps (get the schema, act on "schema not found", validate), or a long script checks fields one by one |
| Schema names offered as a list on the validation activity | Pick list | Workflow engineers copy a schema into an activity input or a variable default |
| A schema store that keeps schemas by name and version, readable by the documentation of your API as well | Host setting | Workflow engineers copy schemas between workflows, or the API documentation and the validation disagree |
| A rule set input on the validation activity, or a decision table, for rules across fields | Decision activity | A hand-written script checks rules that a schema cannot express |
| The standard "not valid" answer, so every 400 body has one shape | Activity | A script maps validation findings to the failure body, and workflow engineers copy that script |

If you ask for the validation activity, give these facts:

- what it validates;
- the shape of a finding (location, rule code, message);
- the fault if the activity cannot find or read the schema.

A validation result must be a typed list, not a text that callers search. See [Catalogue of building blocks](../best-practices/building-blocks.md).

## Elsa 4 capabilities used

- **Outcomes**: the activity declares Valid and Invalid. The host checks them when you publish the workflow.
- **Typed inputs**: workflow and activity inputs have a type, a Required mark and a default. The host refuses a start with a missing input or an input of the wrong type, before the first step.
- **Input checks and defaults on every start**: the host also checks the inputs and fills the defaults when an HTTP Endpoint or an Event starts the workflow. *Not yet run by the default host.*
- **Pick lists on inputs**: you select the schema name from a list that the host supplies.
- **[HTTP Endpoint](../reference/activities/http/http-endpoint.md)**: refuses unreadable and oversized requests before the workflow starts.
- **[HTTP Endpoint upload checks](../reference/activities/http/http-endpoint.md)**: the host refuses an upload outside the file limits of the endpoint with 413 or 415, before the workflow starts.
- **[Write HTTP Response](../reference/activities/http/write-http-response.md)**: sends the findings as JSON.
- **[Fault](../reference/activities/primitives/fault.md)**: for a validation that cannot run.

## Checks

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
