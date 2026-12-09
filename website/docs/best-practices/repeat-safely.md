---
id: repeat-safely
title: Survive a repeated request
principles: [failure-and-rejection-differ, diagram-is-the-procedure, activity-is-a-technical-capability]
capabilities: [start-idempotency-key, set-correlation-id, operation-key, outcomes, standalone-triggers]
evidence: field
---

# Survive a repeated request

## Problem

The same request can arrive twice. The caller did not get an answer in time and tries again. A user clicks twice. A message is delivered again after a restart. A file that was imported yesterday is still in the folder today.

If every arrival starts the work from the beginning, the customer gets two policies, an invoice is booked twice, or a bank statement is imported twice. The repeat is not an error by the caller. Retrying is the correct thing to do when an answer is missing.

## Practice

**Assume that every request arrives twice. A repeated start returns the first run, a repeated business request gets a business answer, and a repeated write happens once.**

```mermaid
flowchart LR
    A([Application arrives<br/>with a request key]) --> B[Register application]
    B -->|Registered| C[Assess application]
    B -->|Already registered| D[Answer with the earlier result]
```

Three layers work together. The start of the run is protected by a key that the caller sends. The business request is protected by a business key and a step that asks "do we have this already?". Each write to another system is protected by a key that the engine gives to the activity.

Four rules follow:

1. **The caller sends a key with a start, and sends the same key when it retries.** The same key with the same request never starts a second run.
2. **"Is this already in progress?" is a business step with its own outcome.** It uses a business key such as the application number, and its answer has a drawn path.
3. **"Already done" is a business answer, not a failure.** A file that was imported before is skipped and counted. It does not stop the import. See [Tell failure from rejection](fail-and-reject.md).
4. **An activity that writes does so at most once per operation key.** A step that is run again after a crash or a retry does not write twice.

## In the workflow

1. Agree the request key with the caller: one key per business request, the same on every retry, and hard to guess, such as a UUID. A key is 1 to 128 visible characters without spaces.
2. Have the caller send it with the start:
   - for a start through the runtime API, as the idempotency key in the start request;
   - for a start through a standalone HTTP trigger, in the `Idempotency-Key` header.
3. Know what the caller gets on a repeat, and tell them:
   - the same key and the same request: no new run. The answer names the first run and marks the attempt as a duplicate;
   - the same key and a different request: a conflict. The caller must not reuse a key for other content;
   - no answer, or "busy": retry with the same key.
4. Remember that a start key is kept for a limited time, one hour by default for a start through the runtime API. It protects against retries. It does not protect against the same application sent again next week. That is the next step.
5. Add the business check as the first business step: "Register application", with the outcomes **Registered** and **Already registered**. Draw what happens on the second: answer with the earlier result, or tell the caller that the request is in progress.
6. Set the correlation id of the run to the business key with **Set Correlation Id**, so that the run and the runs it starts can be found by it. See [Keep process context](carry-context.md).
7. For writes, use the activities for that system. Do not build a write from a plain HTTP call when a repeat would do harm. See [Call another system](call-a-system.md).
8. In an import, make "imported before?" a step for each file or record, with the outcomes **New** and **Imported before**. See [Run a job over many items](process-many-items.md).

Give a keyed start a workflow that stores its runs. A workflow with the persistence mode Ephemeral keeps no record of the start, so a start with a key is refused there.

## Provided by the .NET engineer

| What | Why |
|---|---|
| Write activities that pass the operation key of the step to the other system | So that system applies the write at most once, also after a crash or a retry |
| A registration activity per kind of business request, with the outcomes Registered and Already registered | So the business check is one step and not a query plus a script |
| An "imported before?" check that reads the system of record | So an import can be run again safely |
| A caller-side rule: the client sends the key and repeats it | So retries by your own applications are safe too |
| The agreement with the owner of each system that it accepts and remembers the key | So "at most once" holds on the other side |

The operation key is available to every activity on its execution context. It is the same on every run of the same step: after a crash, after an automatic retry and after a retry by an operator. See [Undo partial work](undo-partial-work.md) for what the other system must do with it.

Signs that something is missing:

- A workflow generates its own identifier for a request at the start, so two arrivals of one request can never be matched.
- A script searches earlier records to find out whether a request is new.
- A write activity has no key that the other system can recognise.

## Elsa 4 capabilities used

- **Start idempotency key**: a repeat with the same key and the same request returns the first run; a repeat with other content is refused as a conflict; the key is kept for a limited time; a start that keeps no record refuses a key.
- **Standalone HTTP trigger**: the `Idempotency-Key` header, with the same rule for a repeat and for changed content.
- **Set Correlation Id**, and the correlation id that dispatched runs take over.
- **Operation keys** on activities.
- **Outcomes**, for "already registered" and "imported before".

Scheduled starts need nothing from the author here: one occurrence of a schedule starts one run, also when the trigger fires it more than once.

## Signs it is going wrong

- Two runs for one business request, a few seconds apart.
- A run that fails with "already exists" from another system.
- An import that stops at the first file it has seen before.
- A caller that is told to "wait and not retry".
- A new random id as the only identity of a request.

## Checks

- [ ] Every start by another system or application carries an idempotency key, and the caller repeats the key on a retry.
- [ ] Every process that creates something has a business check with a drawn path for "already registered".
- [ ] No "already done" situation ends in a fault.
- [ ] Every activity that writes to another system uses the operation key.
- [ ] Every import step checks what was imported before and has an outcome for it.
- [ ] No workflow that is started with a key has the persistence mode Ephemeral.
