# Keep large and sensitive values safe

## Problem

Some values must not go through a workflow as ordinary data. For example, a claim arrives with photos and a medical report. A step needs the key of the document archive. An application contains a bank account number and a date of birth.

A run is durable. The host stores all that the workflow keeps with the run, and shows it in the history of the run. So the host writes a large document again and again. All people who can open a run can read a key. Personal data stays in the history long after the process ends.

## What Elsa 4 does for you

- A secret store keeps each secret. A credential input of an activity built in code reads its secret when the step runs. A connection reads its own secrets. The run records only the reference.
- The host refuses to publish a secret on any input that is not a credential input. For example, it refuses a secret in:
  - a variable
  - a script, or an expression that combines it with other text
  - a log line
  - the body of **Write HTTP Response**
  - the inputs that **Dispatch Workflow** gives
  - an input of a [reusable activity](../glossary.md#reusable-activity)
- The host masks a value from a secret in the [faults](../glossary.md#fault) and [incidents](../glossary.md#incident) that it records.
- An activity can mark an input as sensitive. The host keeps the value of that input out of the warnings that it shows.
- The host refuses a request body above its size limit before the workflow starts.
- **Send HTTP Request** stops reading an answer above its size limit. It ends on the outcome **ResponseTooLarge**.

The host stores the variables of the run and the latest result of each step. It also stores a masked value. The operator sets how long the host keeps the run history.

## Practice

**Keep the document in a store and give its reference. Bind a secret to the activity that uses it, and to nothing else. Keep personal data only as far as the process needs it.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Receive claim with documents] --> B[Store documents]
    B --> C[Assess claim]
    C --> D[Add documents to claim file]
```

| The value | How the workflow keeps it |
|---|---|
| A document or a file | A reference, with its name and the few facts that the process decides on |
| A large answer, of which a later step needs one value | Only that value, taken in the expression of the next input |
| A value that only one step needs | Nothing. One activity gets it, uses it and drops it |
| A key, a token or a password | Nothing. A connection, or a secret bound to the input that uses it |
| Personal data | Only the fact that a decision needs, such as the age. Use inputs that the activity marks as sensitive |

## Why

- **The host stores what a workflow keeps with the run.** That is each variable, each output and the inputs of each activity.
- **The host writes a large value again with each save.** Runs become slower while the process continues.
- **Each person who may inspect the values of a run can read a key in it.** The key also stays in stored runs after it is rotated.
- **Personal data in a run stays as long as the run history.** That is often longer than the process needs it.
- **A mask hides a value. It does not remove it.** The host still stores a masked value with the run.

## Rules

1. **Choose what the workflow keeps, and know that the host stores it.** Each variable, output and input is part of the run.
2. **Give a large value as a reference.** The document stays in a store. The workflow keeps its id, its name and the few facts that the process decides on.
3. **A value that only one step needs stays inside that step.** One activity gets it, uses it and drops it. The activity returns the result: a status, an id or a summary.
4. **Bind a secret where you use it.** The credential input of the activity that needs the key refers to the secret by name. The host refuses a secret on any other input. The run stores the reference, never the value. See [Call another system](call-a-system.md).
5. **Keep personal data only as far as the process needs it.** If a path depends on the age, keep the age or the decision, not the full application.

## In the workflow

1. If a request brings a document, store it in the first step. Continue with the reference. Do not put the document in a variable.
2. Give the reference to reusable activities and dispatched workflows. Each step that needs the content reads it through an activity.
3. If a step needs a value from a large answer, take that value in the expression of the next input. Do not keep the full answer. See [Map data between shapes](transform-data.md).
4. For a credential, select the secret in the secret picker on the activity input. In most cases, you select a **Connection** and never see a secret.
5. Do not try to move a secret through the workflow. The host refuses to publish it in a variable, a script, a log line or a response body. It also refuses it in the inputs of a dispatch or of a reusable activity.
6. If more than one activity needs the same secret, bind each of them to that secret.
7. Bind personal data to inputs that the activity marks as sensitive.
8. Know the limits that apply to you as a workflow engineer:

| Where | Limit |
|---|---|
| The body of a request to an HTTP Endpoint | 1 MiB, unless the host changes it. The host refuses a larger request with 413 before the workflow starts |
| Files uploaded to an HTTP Endpoint | The host checks them against the file size limit and the allowed types of the endpoint, before the workflow starts. An accepted file becomes part of the run |
| The answer to Send HTTP Request | 256 KiB. The host cannot change it. A larger answer ends on the outcome **ResponseTooLarge**, without the body |
| The data of a user task | The prefill and the response of each task can each use a maximum of 64 KiB of JSON |

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Store activities: "Store document" returns a reference, "Get document" and "Delete document" take one | Activity | A workflow calls a store with Send HTTP Request. Or the workflow saves the same document at more than one point "to be sure" |
| Activities that get, use and drop a value, such as "Add documents to claim file". It takes references and returns a status | Activity | Variables contain full messages that only one later step reads |
| A connection for each system that needs a key | Connection | The name of a variable is a token, a key or a connection description. Or a script makes a header from a credential |
| Credential inputs on activities that need a key and have no connection | Activity | Somebody types a key into an input, or an input reads a key from a variable |
| Sensitive inputs on activities that take personal data | Activity | A bank account number is visible in the inputs of a step |
| A mark on each input that an activity copies into its result, its own stored data or a fault | Activity | Somebody can read a secret in a run, because the secret is bound to such an input |
| A secret store, with rotation | Host setting | A definition, an export or a run contains a secret |
| Retention, deletion and access rights for the document store | Agreement | Nobody knows how long the store keeps a document, or who deletes it |
| The host limit for the size of a request | Host setting | The host refuses a request with a large file, and nobody knows which limit applied |

A credential input accepts a secret reference or nothing. The host reads a secret each time the activity starts and again after each wait. So the activity gets a rotated secret without a change to the workflow.

## Elsa 4 capabilities used

- **Storage driver of a variable**: the default stores the value with the run. The Memory driver never stores it, and the value lasts until the workflow waits. The platform team can add a driver that keeps the value in another store.
- **Secrets**: a secret store keeps the secrets. The host reads a secret binding on a credential input at each activation. The published workflow keeps only the reference. The run never holds the value.
- **Masking**: the host masks a value from a secret in the faults and incidents that it records.
- **Refused secret bindings**: the host refuses to publish a secret on any input that is not a credential input of an activity built in code.
- **Sensitive inputs**: the activity declares them. The host keeps their values out of the warnings that it shows.
- **Credential inputs**: an activity built in code declares them. They accept only a secret reference.
- **Request size limit of the host**: the host refuses a request body above the limit with 413 before the workflow starts.
- **[HTTP Endpoint upload checks](../reference/activities/http/http-endpoint.md)**: the host checks the file size and the allowed types before the workflow starts.
- **[Send HTTP Request answer limit](../reference/activities/http/send-http-request.md)**: an answer above the limit ends on ResponseTooLarge.
- **Run history**: shows the variables and the outputs of a run to the people who may read it.

## Checks

- [ ] No variable contains a document, a file or a full answer that only one step uses.
- [ ] Workflows give documents to each other as references.
- [ ] No variable contains a credential, a token or a key.
- [ ] No input, header or address contains a credential, a token or a key as text.
- [ ] No script contains or makes a credential, a token or a key.
- [ ] Each credential is a secret binding or comes from a connection.
- [ ] Its activity marks each input that takes personal data as sensitive.
- [ ] Variables contain only the personal data that a later decision or step reads.
- [ ] No step gets personal data that it does not use.
- [ ] No process stores the same document at more than one point.
- [ ] Each endpoint that takes files has upload limits.
