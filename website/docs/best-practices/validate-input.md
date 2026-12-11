# Validate input and report errors

## Problem

A request arrives and something is wrong with it. The birth date is missing. The start date lies in the past. The product code does not exist.

The sender must hear what is wrong, all of it, in one answer. The process must never start on data it cannot use. When each workflow checks in its own way, the same request is checked three times on its way in, the sender gets a different error shape per endpoint, and a request that is not valid is reported as a server error.

## What you get without doing anything

Part of the checking is done before your workflow runs:

- **HTTP Endpoint** refuses a body that cannot be read (400), a body that is too large (413) and a content type the endpoint does not read (415).
- A workflow start is refused when a required input is missing, when a value has the wrong type, or when an input name is not declared by the workflow.
- A standalone HTTP trigger that maps a request to inputs answers the same input findings with 400.
- Publication refuses an activity whose required input has no value.

These are a guard on shape. They report in the engine's words, not in the words your senders expect. Elsa 4 has no validation activity of its own: the choice of schema language and rule engine is left to you.

## Practice

**Validate once, where the data enters. One activity gives one of two outcomes, Valid or Invalid, and Invalid carries a list of findings.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Receive application] --> B[Validate application]
    B -->|Valid| C[Start the application process]
    B -->|Invalid| D[Answer: not valid, with findings]
```

| What is checked | Example | Use |
|---|---|---|
| The shape of the data | "Birth date is a date" | The validation activity, with a schema |
| A business rule | "The applicant is too old for this product" | A decision with an outcome of its own. See [Make a business decision](decide.md) |
| That the process can run | "The policy number is given" | Typed and **Required** inputs on the process |

## Why

- **The sender needs all findings at once.** An answer that names the first error only makes the sender submit again for each next one.
- **Checking again behind the edge adds nothing.** The data has already been checked. A second check can only disagree with the first.
- **One shape of findings serves every sender.** Senders can handle "not valid" the same way at every endpoint.
- **Not valid is not a failure.** A request that is not valid and is answered with a server error makes the sender retry a request that can never succeed.

## Rules

1. **Validate at the edge and nowhere else.** The workflow that receives the data validates it. The workflows behind it declare typed inputs and trust them.
2. **Invalid is a business answer, not a failure.** It is an [outcome](../glossary.md#outcome), and the workflow answers it, over HTTP with 400 and the findings. A validation that cannot do its work, for example because its schema is not found, is a failure and [faults](../glossary.md#fault). See [Tell failure from rejection](fail-and-reject.md).
3. **Findings are a list with one shape.** Each finding says where, which rule, and a text for the sender. All findings come back at once.
4. **A schema is referenced by name.** It lives where it can be versioned and shared. It is never pasted into an activity or a variable. A change to a schema is a change to a contract; see [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).
5. **Shape and business rules are two things.** For example, "Birth date is a date" is validation. "The applicant is too old for this product" is a decision with an outcome of its own. See [Make a business decision](decide.md).

## In the workflow

1. Place the validation activity directly after the data enters: after **HTTP Endpoint**, after reading a file, after receiving an event.
2. Give it the data and select the schema by name from the list.
3. Connect **Valid** to the process.
4. Connect **Invalid** to the answer. Over HTTP, use **Write HTTP Response** with status code 400 and the findings as **Body**. Pass the findings as they are. Do not rebuild them in a script.
5. Do not connect a path for "the validation itself failed". The activity faults, and the endpoint answers for it. See [Offer a process over HTTP](expose-http-api.md).
6. On the process behind the edge, declare each input with a type and mark it **Required** where the process cannot run without it. Do not validate again there.
7. When a list of items must be validated, validate the list in one step. Do not loop and collect errors in a variable.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| A validation activity, such as "Validate application" or one general "Validate against schema", with the outcomes Valid and Invalid and a typed list of findings | Activity | A validation takes several steps (fetch the schema, handle "schema not found", validate), or a long script checks fields one by one |
| Schema names offered as a list on the validation activity | Pick list | A schema is pasted into an activity input or a variable default |
| A schema store that keeps schemas by name and version, readable by the documentation of your API as well | Host setting | Schemas are copied between workflows, or the API documentation and the validation disagree |
| A rule set input on the validation activity, or a decision table, for rules across fields | Decision activity | A hand-written script checks rules that a schema cannot express |
| The standard "not valid" answer, so every 400 body has one shape | Activity | A script maps validation errors to the error body, and that script is copied |

When you ask for the validation activity, give what is validated, the shape of a finding (location, rule code, message), and the fault for a schema that is not found or cannot be read. A validation result must be a typed list, not a text that callers search. See [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **Outcomes**: Valid and Invalid are declared on the activity and checked when the workflow is published.
- **Typed inputs**: workflow and activity inputs have a type, a Required mark and a default. A start with a missing or wrongly typed input is refused before the first step.
- **Pick lists on inputs**: the schema name is chosen from a list the host supplies.
- **[HTTP Endpoint](../reference/activities/http/http-endpoint.md)**: refuses unreadable and oversized requests before the workflow starts.
- **[HTTP Endpoint upload checks](../reference/activities/http/http-endpoint.md)**: an upload outside the endpoint's file limits is refused with 413 or 415 before the workflow starts.
- **[Write HTTP Response](../reference/activities/http/write-http-response.md)**: sends the findings as JSON.
- **[Fault](../reference/activities/primitives/fault.md)**: for a validation that cannot run.

## Checks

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
