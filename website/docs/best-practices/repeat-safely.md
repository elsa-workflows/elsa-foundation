# Survive a repeated request

## Problem

The same request can arrive twice. A broker's system sends an application, gets no answer in time, and sends it again. A user clicks twice. A message is delivered again after a restart. A file that was imported yesterday is still in the folder today.

The quick way is to start the work from the beginning on every arrival. Then the customer gets two policies, an invoice is booked twice, or a bank statement is imported twice. The repeat is not an error by the caller. Retrying is the correct thing to do when an answer is missing.

## What you get without doing anything

- A start that carries an idempotency key is started once. The same key with the same request returns the first run. The same key with other content is refused as a conflict.
- A standalone HTTP trigger applies the same rule to the `Idempotency-Key` header.
- One occurrence of a schedule starts one run, also when the trigger fires it more than once.
- Every step has an [operation key](../glossary.md#operation-key). It stays the same when the step runs again: after a crash, after an automatic retry and after a retry by an operator.

What is *not* done for you: a start key is kept for a limited time, one hour by default for a start through the runtime API. The engine does not recognise the same application sent again next week. And the operation key protects a write only when the activity sends it and the other system checks it.

## Practice

**Assume that every request arrives twice. A repeated start returns the first run, a repeated business request gets a business answer, and a repeated write happens once.**

For example, in an insurance company:

```mermaid
flowchart LR
    A([Application arrives<br/>with a request key]) --> B[Register application]
    B -->|Registered| C[Assess application]
    B -->|Already registered| D[Answer with the earlier result]
```

| Repeat | Protected by | Answer on a repeat |
|---|---|---|
| The caller retries a start | A request key that the caller sends with the start | The first run, marked as a duplicate |
| The same business request is sent again later | A business key and a registration step | The outcome **Already registered**, with a drawn path |
| A step runs again after a crash or a retry | The operation key, sent by the write activity | The other system applies the write once |

## Why

- **Retries are normal.** A caller that gets no answer cannot know whether the work was done. It must be able to ask again without harm.
- **Each layer covers a different repeat.** The start key covers a retry within minutes. The business check covers the same request on another day. The operation key covers a step that the engine runs again.
- **"Already done" is an answer, not a failure.** When a repeat ends in a fault, an import stops at the first file it has seen before, and an operator is called for something the business expected.

## Rules

1. **The caller sends a key with a start, and sends the same key when it retries.** The same key with the same request never starts a second run.
2. **"Is this already in progress?" is a business step with its own outcome.** It uses a business key such as the application number, and its answer has a drawn path.
3. **"Already done" is a business answer, not a failure.** A file that was imported before is skipped and counted. It does not stop the import. See [Tell failure from rejection](fail-and-reject.md).
4. **An activity that writes does so at most once per operation key.** A step that is run again after a crash or a retry does not write twice. Such an activity says in its description that it is safe to repeat.
5. **A keyed start needs a workflow that stores its runs.** A workflow with the [persistence mode](../glossary.md#persistence-mode) Ephemeral keeps no record of the start, so a start with a key is refused there.

## In the workflow

1. Agree the request key with the caller: one key per business request, the same on every retry, and hard to guess, such as a UUID. A key is 1 to 128 visible characters without spaces.
2. Have the caller send it with the start:
   - for a start through the runtime API, as the idempotency key in the start request;
   - for a start through a standalone HTTP trigger, in the `Idempotency-Key` header.
3. Know what the caller gets on a repeat, and tell them:
   - the same key and the same request: no new run. The answer names the first run and marks the attempt as a duplicate;
   - the same key and a different request: a conflict. The caller must not reuse a key for other content;
   - no answer, or "busy": retry with the same key.
4. Write in the workflow's description how each caller sends the request key.
5. Add the business check as the first business step: "Register application", with the outcomes **Registered** and **Already registered**. Draw what happens on the second: answer with the earlier result, or tell the caller that the request is in progress.
6. Set the [correlation id](../glossary.md#correlation-id) of the run to the business key with **Set Correlation Id**, so that the run can be found by it. See [Keep process context through the steps](carry-context.md).
7. For writes, use the activities for that system whose description says they are safe to repeat. Do not build a write from a plain HTTP call when a repeat would do harm. See [Call another system](call-a-system.md).
8. In an import, make "imported before?" a step for each file or record, with the outcomes **New** and **Imported before**. See [Run a job over many items](process-many-items.md).

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Write activities that send the operation key of the step to the other system, and say "safe to repeat" in their description | Activity | A run fails with "already exists" from another system, or a write activity sends no key the other system can recognise |
| A registration activity per kind of business request, with the outcomes Registered and Already registered | Activity | Two runs exist for one business request, or a script searches earlier records to find out whether a request is new |
| An "imported before?" check that reads the system of record | Activity | An import stops at the first file it has seen before |
| A rule for each caller: it sends a request key with a start and repeats it on a retry | Agreement | A workflow makes its own identifier for a request at the start, or a caller is told to wait and not retry |
| The agreement with the owner of each system that it accepts and remembers the operation key | Agreement | A write activity sends a key, but nobody knows whether the other system checks it |

When you ask for a write activity, say which system it writes to and that a repeat must not write twice. The other system must recognise the key; see [Undo partial work](undo-partial-work.md). How to ask is on [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **Start idempotency key**: a repeat with the same key and the same request returns the first run; a repeat with other content is refused as a conflict; the key is kept for a limited time; a start that keeps no record refuses a key.
- **Standalone HTTP trigger**: the `Idempotency-Key` header, with the same rule for a repeat and for changed content.
- **[Set Correlation Id](../reference/activities/primitives/set-correlation-id.md)**: gives the run its business key.
- **Operation keys**: a fixed key per step that stays the same when the step runs again.
- **Outcomes**: named answers such as "Already registered" and "Imported before".

## Checks

- [ ] The workflow's description says how each caller sends a request key with a start.
- [ ] Every process that creates something has a business check with the outcome **Already registered**.
- [ ] Every **Already registered** outcome is connected to a path.
- [ ] No "already done" situation ends in a fault.
- [ ] Every activity that writes to another system says in its description that it is safe to repeat.
- [ ] Every import step checks what was imported before and has an outcome for it.
- [ ] No workflow that is started with a key has the persistence mode Ephemeral.
- [ ] No workflow makes a new random identifier at the start as the only identity of a request.
- [ ] In the runs, no business key is the correlation id of two runs that both passed **Registered**.
