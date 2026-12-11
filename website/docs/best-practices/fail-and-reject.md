# Tell failure from rejection

## Problem

Two very different things can stop a process step from giving the expected result.

- **A rejection.** The step worked and the answer is no. The applicant is too old for the product. The change is not allowed on a cancelled policy.
- **A failure.** The step did not work. The calculation service is down. The answer cannot be read.

A rejection is part of the business procedure: someone decided what happens next. A failure is not: the procedure cannot continue until something is repaired. When both travel the same path, the diagram fills with error handling, and a rejected application is reported as a server error.

## What you get without doing anything

- An activity that cannot do its work raises a [fault](../glossary.md#fault). The engine opens an [incident](../glossary.md#incident) for it.
- The workflow's [incident strategy](../glossary.md#incident-strategy) decides what happens to the run. When you choose nothing, the host's default applies, which is **Fault** unless the host is set up otherwise.
- Operators see the incident with its code, message and category, and can act on it from the run.
- The [outcomes](../glossary.md#outcome) of an activity or a reusable activity are declared, and checked when the workflow is published.
- An HTTP Endpoint answers failures for you: 400 for a request it cannot read, 408 for a run that does not answer within the reply deadline, 500 for a run that faults.

What is not done for you is the business answer to a failure. When the caller must be told that the request could not be handled, or completed steps must be undone, that is drawn once, at the boundary of the process.

## Practice

**A rejection is an outcome with a business name. A failure is a fault and is not drawn after each step. A failure is drawn in one place only: at the boundary of the process, where the business must act on it.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Assess application] -->|Accepted| B[Issue policy]
    A -->|Rejected| C[Inform applicant]
    A -->|To be assessed| D[Create assessment task]
```

Three outcomes, three business paths. There is no "failed" path in this diagram. If "Assess application" cannot do its work, it faults.

| What happened | How it shows | Where it is drawn |
|---|---|---|
| The step worked and the answer is no | A declared outcome with a business name, such as "Rejected" | After the step, as a business path |
| The step did not work | A fault, with a code and a category | Nowhere; the incident strategy decides |
| The step did not work, and the business must act on it | A path with a business name, such as "Could not be handled" | Once, at the boundary of the process: the report to the caller, or the undo of completed steps |

## Why

- **A rejection is a business answer.** The business decided what follows, so the diagram shows it.
- **A failure needs a repair, not a path.** Drawing it after every step doubles the diagram and hides the business procedure.
- **One place to handle failure is one place to get it right.** Failure paths drawn per step are forgotten on some steps and differ on others.
- **A code and a category tell the person who repairs it what happened.** They do not have to open the workflow.
- **A rejection reported as a failure misleads the caller.** A customer who is too old for a product did not meet a server error.

## Rules

1. **Every answer the business acts on is a declared outcome**, with a business name.
2. **A failure raises a fault and is not drawn after each step.** No decision after each step that asks "did it work?".
3. **Draw a failure once, at the boundary where the business acts on it.** Give that path a business name. See [Report the result to whoever started the process](notify-the-caller.md).
4. **A fault carries a code and a category**, so the person who repairs it knows what it is without opening the workflow.
5. **Work that must be undone after a failure goes in a compensation scope**, not in hand-drawn undo paths. See [Undo partial work](undo-partial-work.md).

## In the workflow

**In a reusable activity** (a sub-process you build as a graph):

1. Declare its outcomes: one per business answer.
2. End each business path with **Complete** and the outcome for that path. When the outcome follows from a value, use the computed outcome on Complete in place of a switch with one Complete per case.
3. Return the details of a rejection as output: the reason, the rule, the text for the customer.
4. Where the sub-process finds something it cannot handle, use **Fault** with a code, a message and a category. Do not turn it into an outcome called "Failed".

**In the calling workflow:**

1. Connect every declared outcome. Each is a business path.
2. Do not add checks on the result to find out whether the step worked. If it completed, it worked.
3. Some built-in activities have failure outcomes, such as **Failed**, **Timeout** and **Unmatched status code** on **Send HTTP Request**; see [Call another system](call-a-system.md). Connect each to a **Fault** with a code and a category, or to the boundary path where the business acts on it.

**For the workflow as a whole:**

1. Choose the incident strategy. It is in the workflow's Properties, under **Failure handling**.
   - **Fault**: the run stops at the failure and an incident is opened. Use this for a transaction where later steps depend on earlier ones.
   - **Continue with incidents**: the incident is opened and the rest of the workflow carries on. Use this only when the remaining work does not depend on the failed step.
2. Write the reason for the choice in the workflow's description.
3. Where the workflow has written to other systems and a later step may fail, put those writes in a **Compensation Scope** and give each one the activity that undoes it. See [Undo partial work](undo-partial-work.md).
4. Where the caller must hear about every ending, split the process: an outer workflow that dispatches the inner process, waits, and reports "Could not be handled" when the inner run faults. See [Report the result to whoever started the process](notify-the-caller.md).
5. For a workflow behind an HTTP Endpoint, let the endpoint answer for failures. Write a response yourself only for business answers, rejections included.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Activities that declare their business outcomes | Activity | A decision after a step tests a success flag or a status code that the activity returned |
| Activities that fault with a stable code, a category and a clear message | Activity | Incidents cannot be triaged, or the same failure has different codes in different places |
| A short published list of fault codes and categories | Agreement | Reusable activities use codes and categories that nobody else recognises |
| An undo activity for each activity that writes to another system | Undo activity | A write must be undone when a later step fails, and the undo is drawn by hand |
| A custom incident strategy, when the two built-in ones do not fit | Host setting | Certain fault categories must go to another team |
| A scope activity for a duty that must be fulfilled however the work inside it ends | Activity | A reservation must be released on every way out; see [Protect an entity from concurrent change](protect-an-entity.md) |

When you ask for an activity, list its business answers and its failures separately. The answers become outcomes; the failures become faults with a code and a category. See [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **Outcomes**: declared on an activity or a reusable activity, checked when the workflow is published.
- **[Complete](../reference/activities/runtime/complete.md)**: ends a reusable activity with one of its declared outcomes, with several, or with a computed one.
- **[Fault](../reference/activities/primitives/fault.md)**: raises a fault with a code, a message, a category and a fault type.
- **Incident strategies Fault and Continue with incidents**: selected per workflow.
- **Other incident strategies**: a host can add its own. *Not yet run by the default host.*
- **Incidents and run history**: where a failure is seen and acted on.
- **[Compensation Scope](../reference/activities/compensation/compensation-scope.md)**: undoes completed steps, newest first, when a later step fails. *Not yet run by the default host.*
- **[HTTP Endpoint fault answers](../reference/activities/http/http-endpoint.md)**: fixed status codes for failures.
- **Installed activities with child activities**: a scope activity built in code that runs the steps placed inside it. *Not yet run by the default host.*

## Checks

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
