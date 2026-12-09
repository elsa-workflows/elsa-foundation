---
id: validate-input
title: Validate input and report errors
principles: [failure-and-rejection-differ, activity-is-a-technical-capability, configuration-is-named]
capabilities: [validation-activity, outcomes, typed-inputs, write-http-response, input-options]
evidence: field
---

# Validate input and report errors

## Problem

A request arrives and something is wrong with it. The birth date is missing. The start date lies in the past. The product code does not exist.

The sender must hear what is wrong, all of it, in one answer. The process must never start on data it cannot use. When each workflow checks in its own way, the same request is checked three times on its way in, the sender gets a different error shape per endpoint, and a request that is not valid is reported as a server error.

## Practice

**Validate once, where the data enters. One activity gives one of two outcomes, Valid or Invalid, and Invalid carries a list of findings.**

```mermaid
flowchart LR
    A[Receive application] --> B[Validate application]
    B -->|Valid| C[Start the application process]
    B -->|Invalid| D[Answer: not valid, with findings]
```

Five rules follow:

1. **Validate at the edge and nowhere else.** The workflow that receives the data validates it. The workflows behind it declare typed inputs and trust them.
2. **Invalid is a business answer, not a failure.** It is an outcome, and the workflow answers it, over HTTP with 400 and the findings. A validation that cannot do its work, for example because its schema is not found, is a failure and faults. See [Tell failure from rejection](fail-and-reject.md).
3. **Findings are a list with one shape.** Each finding says where, which rule, and a text for the sender. All findings come back at once.
4. **A schema is referenced by name.** It lives where it can be versioned and shared. It is never pasted into an activity or a variable.
5. **Shape and business rules are two things.** "Birth date is a date" is validation. "The applicant is too old for this product" is a decision with an outcome of its own. See [Make a business decision](decide.md).

## In the workflow

1. Place the validation activity directly after the data enters: after **HTTP Endpoint**, after reading a file, after receiving an event.
2. Give it the data and select the schema by name from the list.
3. Connect **Valid** to the process.
4. Connect **Invalid** to the answer. Over HTTP, use **Write HTTP Response** with status code 400 and the findings as **Body**. Pass the findings as they are. Do not rebuild them in a script.
5. Do not connect a path for "the validation itself failed". The activity faults, and the endpoint answers for it. See [Offer a process over HTTP](expose-http-api.md).
6. On the process behind the edge, declare each input with a type and mark it **Required** where the process cannot run without it. Do not validate again there.
7. When a list of items must be validated, validate the list in one step. Do not loop and collect errors in a variable.

Part of the checking is done before your workflow runs:

| Where | What is refused |
|---|---|
| HTTP Endpoint | A body that cannot be read (400), a body that is too large (413), a content type the endpoint does not read (415), an upload outside the endpoint's file limits (413 or 415) |
| Workflow inputs, at start | A required input that is missing, a value of the wrong type, an input name the workflow does not declare |
| A standalone HTTP trigger that maps a request to inputs | The same input findings, answered with 400 |
| Activity inputs, at publication | A required input without a value |

Use these for what they are: a guard on shape. They report in the engine's words, not in the words your senders expect, so the validation activity stays the place where findings for the sender are made.

## Provided by the .NET engineer

A **validation activity**. The product leaves the choice of schema language and rule engine to you, so the activity is yours to provide.

| Aspect | What to provide |
|---|---|
| Name | What is validated: "Validate application", or one general "Validate against schema" |
| Inputs | The data, and the schema by name. Offer the schema names as a pick list |
| Outcomes | Declared on the activity: **Valid** and **Invalid** |
| Result | A typed list of findings: location, rule code, message |
| Failure | A fault with a stable code and category when the schema is not found or cannot be read |
| Schema store | Schemas kept by name and version, readable by the documentation of your API as well |
| Rule checks | When rules across fields are needed, a second input for the rule set, or a decision table. See [Make a business decision](decide.md) |

Also provide the standard answer for "not valid", so the 400 body has one shape. See [Offer a process over HTTP](expose-http-api.md).

Signs that something is missing:

- Each validation takes three steps: fetch the schema, handle "schema not found", validate.
- A script maps validation errors to the error body, and that script is copied.
- A schema is pasted into an activity input or a variable default.
- A long script checks fields one by one.
- A validation result is a text that callers search for a status code.

## Elsa 4 capabilities used

- **Outcomes**: Valid and Invalid are declared on the activity and checked when the workflow is published.
- **Typed inputs**: workflow and activity inputs have a type, a Required mark and a default. A start with a missing or wrongly typed input is refused before the first step.
- **Pick lists on inputs**: the schema name is chosen from a list the host supplies.
- **HTTP Endpoint**: refuses unreadable and oversized requests before the workflow starts.
- **Write HTTP Response**: sends the findings as JSON.
- **Fault**: for a validation that cannot run.

## Signs it is going wrong

- The same data is validated in the endpoint workflow and again in the process.
- A request that is not valid is answered with a server error.
- A workflow has a copy "without validation".
- A validation loop runs over an empty list, so nothing is checked.
- Validation is switched off by replacing the schema with an empty one.
- The sender gets the first error only and must submit again to see the next.
- Scripts named "fix" follow the validation.

## Checks

- [ ] Data that enters from outside passes one validation activity before any other step uses it.
- [ ] The validation activity has the outcomes Valid and Invalid, and both are connected.
- [ ] Invalid is answered with a business answer that carries all findings.
- [ ] No schema text is in an activity input or a variable.
- [ ] No workflow behind the edge validates the same data again.
- [ ] Inputs of workflows and reusable activities are typed, and Required where needed.
- [ ] No script builds or rewrites the list of findings.
