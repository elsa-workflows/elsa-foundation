# Tell failure from rejection

## Problem

Two very different things can stop a step from giving the expected result.

- **A rejection.** The step worked and the answer is no. For example, the applicant is too old for the product. Or the change is not allowed on a cancelled policy.
- **A failure.** The step did not work. For example, the calculation service is down. Or nobody can read the answer.

A rejection is part of the business procedure: somebody decided what happens next. A failure is not: the procedure cannot continue until somebody repairs something. When both go on the same path, the diagram fills with fault paths. Then the caller gets a server error for a rejected application.

## What Elsa 4 does for you

- If an activity cannot do its work, it raises a [fault](../glossary.md#fault). The host opens an [incident](../glossary.md#incident) for it.
- The [incident strategy](../glossary.md#incident-strategy) of the workflow decides what happens to the run. If you choose nothing, the default of the host applies. That default is **Fault**, unless the host has another setting.
- Operators see the incident with its code and message. They can cancel the run.
- An activity or a reusable activity declares its [outcomes](../glossary.md#outcome). The host checks them when you publish the workflow.
- An HTTP Endpoint answers failures for you:
  - 400 for a request that it cannot read, and 415 for a content type that it does not read
  - 408 for a run that does not answer within the reply deadline
  - 500 for a run that faults

Elsa does not give the business answer to a failure for you. The caller may need to know that the process could not act on the request. Or completed steps may need an undo. You draw that once, at the boundary of the process.

## Practice

**A rejection is an outcome with a business name. A failure is a fault. Do not draw it after each step. Draw a failure in one place only: at the boundary of the process, where the business must act on it.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Assess application] -->|Accepted| B[Issue policy]
    A -->|Rejected| C[Inform applicant]
    A -->|To be assessed| D[Create assessment task]
```

Three outcomes, three business paths. This diagram has no "failed" path. If "Assess application" cannot do its work, it faults.

| What happened | How it shows | Where you draw it |
|---|---|---|
| The step worked and the answer is no | A declared outcome with a business name, such as "Rejected" | After the step, as a business path |
| The step did not work | A fault, with a code and a category | Nowhere. The incident strategy decides |
| The step did not work, and the business must act on it | A path with a business name, such as "Could not be handled" | Once, at the boundary of the process: the report to the caller, or the undo of completed steps |

## Why

- **A rejection is a business answer.** The business decided what comes next, so the diagram shows it.
- **A failure needs a repair, not a path.** A failure path after each step makes the diagram twice as large. It hides the business procedure.
- **One place for failures is one place to make them correct.** If you draw failure paths for each step, you forget some steps, and other steps get different paths.
- **A code and a category tell the person who repairs it what happened.** That person does not have to open the workflow.
- **A rejection that you report as a failure gives the caller wrong information.** A customer who is too old for a product did not meet a server error.

## Rules

1. **Each answer that the business acts on is a declared outcome**, with a business name.
2. **A failure raises a fault. Do not draw it after each step.** Do not put a decision after each step that asks "did it work?".
3. **Draw a failure once, at the boundary where the business acts on it.** Give that path a business name. See [Report the result to whoever started the process](notify-the-caller.md).
4. **A fault has a code and a category.** Then the person who repairs it knows what it is without opening the workflow.
5. **Put work that must be undone after a failure in a compensation scope.** Do not draw undo paths by hand. See [Undo partial work](undo-partial-work.md).

## In the workflow

**In a reusable activity** (a sub-process that you build as a graph):

1. Declare its outcomes: one for each business answer.
2. End each business path with **Complete** and the outcome for that path. If the outcome follows from a value, use the computed outcome on Complete. Do not use a switch with one Complete for each case.
3. Return the details of a rejection as an output: the reason, the rule and the text for the customer.
4. The sub-process can find something that it cannot act on. There, use **Fault** with a code, a message and a category. Do not make it an outcome with the name "Failed".

**In the calling workflow:**

1. Connect each declared outcome. Each is a business path.
2. Do not add checks on the result to see if the step worked. If it completed, it worked.
3. Some built-in activities have failure outcomes. Examples are **Failed**, **Timeout**, **Unmatched status code** and **ResponseTooLarge** on **Send HTTP Request**. See [Call another system](call-a-system.md). Connect each of them to a **Fault** with a code and a category. Or connect it to the boundary path where the business acts on it.

**For the full workflow:**

1. Choose the incident strategy. It is in the Properties of the workflow, under **Failure handling**.
   - **Fault**: the run stops at the failure and the host opens an incident. Use this for a transaction where later steps depend on earlier steps.
   - **Continue with incidents**: the host opens the incident and the rest of the workflow continues. Use this only when the remaining work does not depend on the failed step.
2. Write the reason for the choice in the description of the workflow.
3. The workflow can write to other systems before a later step fails. Put those writes in a **Compensation Scope**. Give each write the activity that undoes it. See [Undo partial work](undo-partial-work.md).
4. If the caller must know about each end, split the process. An outer workflow dispatches the inner process and waits. It reports "Could not be handled" when the inner run faults. See [Report the result to whoever started the process](notify-the-caller.md).
5. If an HTTP Endpoint starts the workflow, let the endpoint answer for failures. Write a response yourself only for business answers, rejections included.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Activities that declare their business outcomes | Activity | A decision after a step tests a success flag or a status code that the activity returned |
| Activities that fault with a stable code, a category and a clear message | Activity | Operators cannot sort the incidents. Or the same failure has different codes in different places |
| A short published list of fault codes and categories | Agreement | Reusable activities use codes and categories that nobody else knows |
| An undo activity for each activity that writes to another system | Undo activity | A write needs an undo when a later step fails, and somebody draws the undo by hand |
| A custom incident strategy, when the two built-in strategies do not fit | Host setting | Some fault categories must go to another team |
| A scope activity for a duty that the workflow must do, however the work inside it ends | Activity | A reservation must be released on each way out. See [Protect an entity from concurrent change](protect-an-entity.md) |

When you ask for an activity, list its business answers and its failures separately. The answers become outcomes. The failures become faults with a code and a category. See [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **Outcomes**: an activity or a reusable activity declares them. The host checks them when you publish the workflow.
- **[Complete](../reference/activities/runtime/complete.md)**: ends a reusable activity with one of its declared outcomes, with more than one, or with a computed one.
- **[Fault](../reference/activities/primitives/fault.md)**: raises a fault with a code, a message, a category and a fault type.
- **Incident strategies Fault and Continue with incidents**: you select one for each workflow.
- **Other incident strategies**: a host can add its own. *Not yet run by the default host.*
- **Incidents and run history**: the operator sees a failure there and acts on it.
- **[Compensation Scope](../reference/activities/compensation/compensation-scope.md)**: undoes completed steps, newest first, when a later step fails. *Not yet run by the default host.*
- **[HTTP Endpoint fault answers](../reference/activities/http/http-endpoint.md)**: fixed status codes for failures.
- **Installed activities with child activities**: a scope activity built in code that runs the steps placed inside it. It derives from Composite Activity.
- **A scope activity that calls a system**: a scope activity with child activities and a connection or credential input, such as one that releases a reservation. *Not yet run by the default host.*

## Checks

- [ ] No reusable activity that you build declares an outcome with the name Fail, Failed or Error next to its business outcomes.
- [ ] Each built-in failure outcome, such as Failed, Timeout, Unmatched status code and ResponseTooLarge on Send HTTP Request, connects to a Fault or to the boundary path.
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
