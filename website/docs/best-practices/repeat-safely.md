# Survive a repeated request

## Problem

The same request can arrive twice. A broker's system sends an application, gets no answer in time, and sends it again. A user clicks twice. After a restart, a queue delivers a message again. A file that the import read yesterday is still in the folder today.

The quick way starts the work from the start at each arrival. Then the customer gets two policies, the finance system books an invoice twice, or the import reads a bank statement twice. The repeat is not a mistake of the caller. When an answer is missing, a retry is the correct thing to do.

## What Elsa 4 does for you

- If a start through the runtime API or a standalone HTTP trigger carries an idempotency key, the host starts the run once for that published version. A workflow in Ephemeral mode refuses a start with a key. The same key with the same request returns the first run. The host refuses the same key with other content as a conflict.
- A standalone HTTP trigger applies the same rule to the `Idempotency-Key` header.
- One occurrence of a schedule starts one run, also when the trigger fires it more than once.
- Every step has an [operation key](../glossary.md#operation-key). The key stays the same when the host runs the same step again, for example after a crash.

What Elsa 4 does *not* do for you: the host keeps a start key for a limited time. For a start through the runtime API, this time is one hour by default. The host does not recognise the same application when it arrives again next week. And the operation key protects a write only if the activity sends the key and the other system checks it. **Send HTTP Request** sends the key in the `Idempotency-Key` header, unless the step sets that header.

## Practice

**Expect that every request arrives twice. A repeated start returns the first run. A repeated business request gets a business answer. A repeated write happens once.**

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
| The same business request arrives again later | A business key and a registration step | The outcome **Already registered**, with a drawn path |
| A step runs again after a crash or a retry | The operation key, sent by the write activity | The other system applies the write once |

## Why

- **Retries are normal.** If a caller gets no answer, it cannot know if the work is complete. The caller must be able to ask again without harm.
- **Each layer covers a different repeat.** The start key covers a retry within minutes. The business check covers the same request on another day. The operation key covers a step that the host runs again.
- **"Already done" is an answer, not a failure.** If a repeat ends in a fault, an import stops at the first known file. Also, the host calls an operator for something that the business expected.

## Rules

1. **The caller sends a key with a start. It sends the same key when it retries.** The same key with the same request never starts a second run.
2. **"Is this already in progress?" is a business step with its own outcome.** The step uses a business key such as the application number. Its answer has a drawn path.
3. **"Already done" is a business answer, not a failure.** The import skips and counts a file that it read before. That file does not stop the import. See [Tell failure from rejection](fail-and-reject.md).
4. **An activity that writes does so at most once per operation key.** If a step runs again after a crash or a retry, it does not write twice. The description of such an activity says that it is safe to repeat.
5. **A start with a key needs a workflow that stores its runs.** A workflow with the [persistence mode](../glossary.md#persistence-mode) Ephemeral keeps no record of the start. So the host refuses a start with a key there.

## In the workflow

1. Agree the request key with the caller. Use one key per business request, the same key on each retry. Make it hard to guess, such as a UUID.
   A key is 1 to 128 visible characters without spaces.
2. Tell the caller to send the key with the start:
   - for a start through the runtime API, as the idempotency key in the start request;
   - for a start through a standalone HTTP trigger, in the `Idempotency-Key` header.
3. Know what the caller gets on a repeat, and tell the caller:
   - the same key and the same request: no new run. The answer names the first run and marks the attempt as a duplicate;
   - the same key and a different request: a conflict. The caller must not use a key again for other content;
   - no answer, or "busy": retry with the same key.
4. Write in the description of the workflow how each caller sends the request key.
5. Add the business check as the first business step: "Register application", with the outcomes **Registered** and **Already registered**.
   Draw what happens on the second arrival. Answer with the earlier result, or tell the caller that the request is in progress.
6. Use **Set Correlation Id** to set the [correlation id](../glossary.md#correlation-id) of the run to the business key. Then you can find the run by that key. See [Keep process context through the steps](carry-context.md).
7. For writes, use the activities for that system whose description says that they are safe to repeat. If a repeat does harm, do not make a write from a plain HTTP call. See [Call another system](call-a-system.md).
8. In an import, make "imported before?" a step for each file or record, with the outcomes **New** and **Imported before**. See [Run a job over many items](process-many-items.md).

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Write activities that send the operation key of the step to the other system, and say "safe to repeat" in their description | Activity | A run fails with "already exists" from another system. Or a write activity sends no key that the other system can recognise |
| A registration activity per kind of business request, with the outcomes Registered and Already registered | Activity | Two runs exist for one business request. Or a script searches earlier records to know if a request is new |
| An "imported before?" check that reads the system of record | Activity | An import stops at the first known file |
| A rule for each caller: it sends a request key with a start and sends the same key on a retry | Agreement | A workflow makes its own identifier for a request at the start. Or a caller must wait and must not retry |
| The agreement with the owner of each system that the system accepts and remembers the operation key | Agreement | A write activity sends a key, but nobody knows if the other system checks it |

When you ask for a write activity, say which system it writes to. Also say that a repeat must not write twice. The other system must recognise the key; see [Undo partial work](undo-partial-work.md). [Extending the toolbox](extending-the-toolbox.md) shows how to ask.

## Elsa 4 capabilities used

- **Start idempotency key**: a repeat with the same key and the same request returns the first run. The host refuses a repeat with other content as a conflict. The host keeps the key for a limited time. A start that keeps no record refuses a key.
- **Standalone HTTP trigger**: the `Idempotency-Key` header, with the same rule for a repeat and for changed content.
- **[Set Correlation Id](../reference/activities/primitives/set-correlation-id.md)**: gives the run its business key.
- **Operation keys**: a fixed key per step that stays the same when the step runs again.
- **Outcomes**: named answers such as "Already registered" and "Imported before".

## Checks

- [ ] The description of the workflow says how each caller sends a request key with a start.
- [ ] Every workflow that creates something has a business check with the outcome **Already registered**.
- [ ] Every **Already registered** outcome is connected to a path.
- [ ] No "already done" situation ends in a fault.
- [ ] Every activity that writes to another system says in its description that it is safe to repeat.
- [ ] Every import step checks what the import read before and has an outcome for it.
- [ ] No workflow that a caller starts with a key has the persistence mode Ephemeral.
- [ ] No workflow makes a new random identifier at the start as the only identity of a request.
- [ ] In the runs, no business key is the correlation id of two runs that both passed **Registered**.
