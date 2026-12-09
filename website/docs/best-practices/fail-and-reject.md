---
id: fail-and-reject
title: Tell failure from rejection
principles: [failure-and-rejection-differ, diagram-is-the-procedure]
capabilities: [outcomes, complete, fault, incident-strategies, incidents, compensation-scope, http-endpoint-fault-mapping]
evidence: field
---

# Tell failure from rejection

## Problem

Two very different things can stop a process step from giving the expected result.

- **A rejection.** The step worked and the answer is no. The applicant is too old for the product. The change is not allowed on a cancelled policy.
- **A failure.** The step did not work. The calculation service is down. The answer cannot be read.

A rejection is part of the business procedure: someone decided what happens next. A failure is not: the procedure cannot continue until something is repaired. When both travel the same path, the diagram fills with error handling, and a rejected application is reported as a server error.

## Practice

**A rejection is an outcome. A failure is a fault. The diagram shows outcomes only.**

```mermaid
flowchart LR
    A[Assess application] -->|Accepted| B[Issue policy]
    A -->|Rejected| C[Inform applicant]
    A -->|To be assessed| D[Create assessment task]
```

Three outcomes, three business paths. There is no "failed" path in this diagram. If "Assess application" cannot do its work it faults, and the workflow's incident strategy decides what happens to the run.

Four rules follow:

1. **Every answer the business acts on is a declared outcome**, with a business name.
2. **A failure raises a fault and is not drawn.** No decision after each step that asks "did it work?".
3. **A fault carries a code and a category**, so the person who repairs it knows what it is without opening the workflow.
4. **Work that must be undone after a failure goes in a compensation scope**, not in hand-drawn undo paths.

## In the workflow

**In a reusable activity** (a sub-process you build as a graph):

1. Declare its outcomes: one per business answer.
2. End each business path with **Complete** and the outcome for that path. When the outcome follows from a value, use the computed outcome on Complete in place of a switch with one Complete per case.
3. Return the details of a rejection as output: the reason, the rule, the text for the customer.
4. Where the sub-process finds something it cannot handle, use **Fault** with a code, a message and a category. Do not turn it into an outcome called "Failed".

**In the calling workflow:**

1. Connect every declared outcome. Each is a business path.
2. Do not add checks on the result to find out whether the step worked. If it completed, it worked.

**For the workflow as a whole:**

1. Choose the incident strategy. It is in the workflow's Properties, under **Failure handling**. When you choose nothing, the host's default applies, which is Fault unless the host is set up otherwise.
   - **Fault**: the run stops at the failure and an incident is opened. Use this for a transaction where later steps depend on earlier ones.
   - **Continue with incidents**: the incident is opened and the rest of the workflow carries on. Use this only when the remaining work does not depend on the failed step.
2. Where the workflow has written to other systems and a later step may fail, put those writes in a **Compensation Scope** and give each one the activity that undoes it. See [Undo partial work](undo-partial-work.md).
3. For a workflow behind an HTTP endpoint, let the endpoint answer for failures. A request it cannot read is answered with 400, a run that does not answer within the reply deadline with 408, and a run that faults with 500. Write a response yourself only for business answers, rejections included.

## Provided by the .NET engineer

| What | Why |
|---|---|
| Activities that declare their business outcomes | So the process engineer connects paths and does not inspect results |
| Activities that fault with a stable code, a category and a clear message | So incidents can be triaged, and the same failure has the same code everywhere |
| A short published list of fault codes and categories | So reusable activities built by process engineers use the same ones |
| Compensations for each activity that writes to another system | So the process engineer can put the write in a compensation scope |
| A custom incident strategy, when the two built-in ones do not fit | For example to route certain fault categories to another team |
| A scope activity for a duty that must be fulfilled however the work inside it ends | For example releasing a reservation. See [Protect an entity](protect-an-entity.md) |

An activity reports a failure by returning a fault with a code, a message, whether it can be retried, a category and a fault type. It does not throw, and it does not return a result with a success flag.

Signs that something is missing:

- Reusable activities have an outcome called "Fail" or "Error" next to their business outcomes.
- A sub-process returns an object with a success flag, a status code and a list of errors.
- The same block of "build error, report it, end" is copied after every step.

## Elsa 4 capabilities used

- **Outcomes**: declared on an activity or a reusable activity, checked when the workflow is published.
- **Complete**: ends a reusable activity with one of its declared outcomes, with several, or with a computed one.
- **Fault**: raises a fault with code, message, category and fault type.
- **Incident strategies**: Fault and Continue with incidents, selected per workflow; a host can add its own.
- **Incidents and run history**: where a failure is seen and acted on.
- **Compensation Scope**: undoes completed steps, newest first, when a later step fails.
- **HTTP endpoint fault mapping**: fixed status codes for failures.

## Signs it is going wrong

- A decision after most steps asks whether the step succeeded.
- A failure path is drawn next to every business path, so each step has two exits and a join.
- A customer-facing "rejected" is reported with a server-error status.
- An HTTP response says 200 while its body says something went wrong.
- An outcome is declared on a reusable activity and no path in its body ever completes with it.
- The undo of a write is drawn by hand on some failure paths and forgotten on others.

## Checks

- [ ] No outcome is named Fail, Failed or Error next to business outcomes.
- [ ] Every declared outcome is reached by at least one Complete, and every outcome is connected by the caller.
- [ ] Every Fault has a code and a category from the published list.
- [ ] No decision tests a success flag or a status code that an activity returned.
- [ ] The workflow's incident strategy is chosen on purpose and the reason is in its description.
- [ ] Writes to other systems that a later failure must undo are in a compensation scope.
- [ ] No response is written by hand for a technical failure.
