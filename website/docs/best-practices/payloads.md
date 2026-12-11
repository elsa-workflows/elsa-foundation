# Handle large or sensitive values

## Problem

Some values should not travel through a workflow as ordinary data. A claim arrives with photos and a medical report. A step needs the key of the document archive. An application holds a bank account number and a date of birth.

A workflow run is durable: what the workflow holds is stored with the run and shown in its history. A large document is then written again and again. A key can be read by everyone who may open a run. Personal data stays in history long after the process has ended.

## What you get without doing anything

- A secret is kept in a secret store. A step that is bound to it reads it when the step runs, and the run records only the reference.
- Publication refuses a secret where it would be stored or shown. That is a variable, a script or an expression that combines it with other text, and a log line. It is also the body of **Write HTTP Response**, the inputs passed by **Dispatch Workflow**, and an input of a [reusable activity](../glossary.md#reusable-activity).
- A value resolved from a secret is masked in [faults](../glossary.md#fault), [incidents](../glossary.md#incident) and logs that the runtime writes.
- A value on an input that its activity marks as sensitive is masked in views and logs.
- The host refuses a request body above its size limit before the workflow starts.
- **Send HTTP Request** stops reading an answer above its size limit and ends on the outcome **ResponseTooLarge**.

Everything else that a workflow holds is stored with the run: every variable, every output and the inputs of every activity. A masked value is stored too. How long run history is kept is set by operations.

## Practice

**Keep the document in a store and pass its reference. Bind a secret to the activity that uses it, and to nothing else. Hold personal data only as far as the process needs it.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Receive claim with documents] --> B[Store documents]
    B --> C[Assess claim]
    C --> D[Add documents to claim file]
```

| The value | How the workflow holds it |
|---|---|
| A document or a file | A reference, with its name and the few facts the process decides on |
| A large answer of which a later step needs one value | That value only, taken in the expression of the next input |
| A value that only one step needs | Nothing: one activity fetches, uses and drops it |
| A key, a token or a password | Nothing: a connection, or a secret bound to the input that uses it |
| Personal data | Only the fact a decision needs, such as the age; on inputs marked sensitive |

## Why

- **What a workflow holds is stored with the run.** That is every variable, every output and the inputs of every activity.
- **A large value is written again with every save.** Runs become slower as the process goes on.
- **A key in a run can be read by everyone who may open the run.** It also stays in stored runs after it is rotated.
- **Personal data in a run lives as long as the run history.** That is often longer than the process needs it.
- **Masking hides a value; it does not remove it.** A masked value is still stored with the run.

## Rules

1. **Choose what the workflow holds knowing that it is stored.** Every variable, output and input is part of the run.
2. **A large value is passed as a reference.** The document stays in a store. The workflow holds its id, its name and the few facts the process decides on.
3. **A value that only one step needs stays inside that step.** One activity fetches, uses and drops it, and returns the result: a status, an id, a summary.
4. **A secret is bound where it is used.** The input of the activity that needs the key refers to the secret by name. The run stores the reference, never the value. See [Call another system](call-a-system.md).
5. **Personal data is kept only as far as the process needs it.** If a branch depends on the age, hold the age or the decision, not the whole application.

## In the workflow

1. When a request brings a document, store it in the first step and continue with the reference. Do not put the document in a variable.
2. Pass the reference to reusable activities and dispatched workflows. Each step that needs the content reads it through an activity.
3. When a step needs a value from a large answer, take that value in the expression of the next input. Do not keep the whole answer. See [Map data between shapes](transform-data.md).
4. For a credential, select the secret in the secret picker on the activity input. In most cases you select a **Connection** and never see a secret at all.
5. Do not try to move a secret through the workflow. Publication refuses it in a variable, a script, a log line, a response body, the inputs of a dispatch and the inputs of a reusable activity.
6. When several activities need the same secret, bind each of them to the same secret.
7. For personal data, bind it to inputs that the activity marks as sensitive.
8. Know the limits you meet as an author:

| Where | Limit |
|---|---|
| The body of a request to an HTTP Endpoint | 1 MiB unless the host changes it. A larger request is refused with 413 before the workflow starts |
| Files uploaded to an HTTP Endpoint | Checked against the endpoint's file size limit and allowed types before the workflow starts. An accepted file becomes part of the run |
| The answer to Send HTTP Request | 256 KiB unless the host changes it. A larger answer ends on the outcome **ResponseTooLarge**, without the body |
| The data of a user task | The prefill and the response of each task can use up to 64 KiB of JSON |

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Store activities: "Store document" returns a reference, "Get document" and "Delete document" take one | Activity | A workflow calls a store with Send HTTP Request, or the same document is saved at several points "to be sure" |
| Activities that fetch, use and drop, such as "Add documents to claim file", which takes references and returns a status | Activity | Variables hold whole messages that only one later step reads |
| A connection for each system that needs a key | Connection | A variable is named after a token, a key or a connection description, or a script builds a header from a credential |
| Credential inputs on activities that need a key and have no connection | Activity | A key is typed into an input or read from a variable |
| Sensitive inputs on activities that take personal data | Activity | A bank account number is visible in the inputs of a step |
| A mark on every input that an activity copies into its result, its own state or a fault | Activity | A secret bound to such an input can be read in a run |
| A secret store, with rotation | Host setting | A secret is in a definition, an export or a run |
| Retention, deletion and access rights for the document store | Agreement | Nobody knows how long a stored document is kept or who deletes it |
| The host limits for request and answer size | Host setting | A request with a large file is refused and nobody knows which limit applied |

A credential input accepts a secret reference or nothing. A secret is resolved each time the activity starts and again after every wait, so a rotated secret is picked up without a change to the workflow.

## Elsa 4 capabilities used

- **Secrets**: a secret store, and a secret binding on activity inputs that is resolved at each activation. The run records the reference and a "withheld" marker.
- **Masking**: a value resolved from a secret is masked in faults, incidents and logs that the runtime writes.
- **Refused secret bindings**: publication refuses a secret on inputs that store, return or show their value.
- **Sensitive inputs**: declared by the activity; the value is masked in views and logs.
- **Credential inputs**: declared by an activity built in code; only a secret reference is accepted. *Not yet run by the default host.*
- **Request size limit of the host**: a request body above the limit is refused with 413 before the workflow starts.
- **[HTTP Endpoint upload checks](../reference/activities/http/http-endpoint.md)**: file size and allowed types checked before the workflow starts.
- **[Send HTTP Request answer limit](../reference/activities/http/send-http-request.md)**: an answer above the limit ends on ResponseTooLarge.
- **Run history**: shows variables, inputs and outputs of a run to those who may read it.

## Checks

- [ ] No variable holds a document, a file or a full answer that only one step uses.
- [ ] Documents are passed between workflows as references.
- [ ] No variable holds a credential, a token or a key.
- [ ] No input, header or address holds a credential, a token or a key as text.
- [ ] No script holds or builds a credential, a token or a key.
- [ ] Every credential is a secret binding or comes from a connection.
- [ ] Every input that takes personal data is marked sensitive by its activity.
- [ ] Personal data in variables is limited to what a later decision or step reads.
- [ ] No step receives personal data that it does not use.
- [ ] No document is stored at more than one point of the same process.
- [ ] Every endpoint that takes files has upload limits set.
