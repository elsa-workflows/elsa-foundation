---
id: payloads
title: Handle large or sensitive values
principles: [pass-data-narrowly, activity-is-a-technical-capability, configuration-is-named]
capabilities: [secrets, secret-binding, sensitive-inputs, store-activity, run-history, http-endpoint-limits]
evidence: field
---

# Handle large or sensitive values

## Problem

Some values should not travel through a workflow as ordinary data. A claim arrives with photos and a medical report. A step needs the key of the document archive. An application holds a bank account number and a date of birth.

A workflow run is durable: what the workflow holds is stored with the run and shown in its history. A large document is then written again and again, a key can be read by everyone who may open a run, and personal data stays in history long after the process has ended.

## Practice

**Keep the document in a store and pass its reference. Bind a secret to the activity that uses it, and to nothing else.**

```mermaid
flowchart LR
    A[Receive claim with documents] --> B[Store documents]
    B --> C[Assess claim]
    C --> D[Add documents to claim file]
```

"Store documents" returns references. "Assess claim" and "Add documents to claim file" receive the references and read what they need.

Five rules follow:

1. **What a workflow holds is stored with the run.** That is every variable, every output and the inputs of every activity. Choose what the workflow holds with that in mind.
2. **A large value is passed as a reference.** The document stays in a store. The workflow holds its id, its name and the few facts the process decides on.
3. **A value that only one step needs stays inside that step.** One activity fetches, uses and drops it, and returns the result: a status, an id, a summary.
4. **A secret is bound where it is used.** The input of the activity that needs the key refers to the secret by name. The run stores the reference, never the value.
5. **Personal data is kept only as far as the process needs it.** If a branch depends on the age, hold the age or the decision, not the whole application.

## In the workflow

1. When a request brings a document, store it in the first step and continue with the reference. Do not put the document in a variable.
2. Pass the reference to reusable activities and dispatched workflows. Each step that needs the content reads it through an activity.
3. When a step needs a value from a large answer, take that value in the expression of the next input. Do not keep the whole answer. See [Map data between shapes](transform-data.md).
4. For a credential, select the secret in the secret picker on the activity input. In most cases you select a **Connection** and never see a secret at all. See [Call another system](call-a-system.md).
5. Do not try to move a secret through the workflow. Publication refuses a secret in the places where it would be stored or shown:
   - a variable, by Set Variable or as a starting value;
   - a script or an expression that would combine it with other text;
   - a log line or a line written to the console;
   - the body of **Write HTTP Response**;
   - the inputs passed by **Dispatch Workflow**;
   - an input of a reusable activity.
6. When several activities need the same secret, bind each of them to the same secret.
7. For personal data, bind it to inputs that the activity marks as sensitive. A sensitive value is masked in views and logs. It is still stored with the run, so rule 5 still applies.
8. Know the limits you meet as an author:

| Where | Limit |
|---|---|
| The body of a request to an HTTP Endpoint | 1 MiB unless the host changes it. A larger request is refused with 413 before the workflow starts |
| Files uploaded to an HTTP Endpoint | Checked against the endpoint's file size limit and allowed types before the workflow starts. An accepted file becomes part of the run |
| The answer to Send HTTP Request | 256 KiB unless the host changes it. A larger answer ends on the outcome **ResponseTooLarge**, without the body |
| The data of a user task | The prefill and the response of each task can use up to 64 KiB of JSON |

## Provided by the .NET engineer

| What | Why |
|---|---|
| Store activities: "Store document" returns a reference, "Get document" and "Delete document" take one | So a workflow passes references and the store is reached in one way |
| Activities that fetch, use and drop: "Add documents to claim file" takes references and returns a status | So bulky data never enters the run |
| Credential inputs on activities that need a key and have no connection | So the designer offers the secret picker and refuses a typed value |
| Sensitive inputs on activities that take personal data | So the value is masked in views and logs |
| A mark on every input that an activity copies into its result, its own state or a fault | So publication refuses a secret there |
| A secret store, with rotation | So no secret is in a definition, an export or a run |
| The store itself: retention, deletion and access rights | The engine commits the run; a document in a store is yours to keep consistent and to delete |
| The host limits for request and answer size | So the limits fit your messages and are the same everywhere |

A credential input accepts a secret reference or nothing. A literal or an expression on it is refused when the workflow is saved. A secret is resolved each time the activity starts and again after every wait, so a rotated secret is picked up without a change to the workflow.

Signs that something is missing:

- A workflow calls a store with Send HTTP Request and an access token in the address.
- Variables hold whole messages that only one later step reads.
- A variable is named after a token, a key or a connection description.
- A script builds a header from a credential.
- The same document is saved at several points "to be sure".

## Elsa 4 capabilities used

- **Secrets**: a secret store, and a secret binding on activity inputs that is resolved at each activation. The run records the reference and a "withheld" marker.
- **Masking**: a value resolved from a secret is masked in faults, incidents and logs that the runtime writes.
- **Credential and sensitive inputs**: declared by the activity, enforced at save and at publication.
- **Refused secret bindings**: on inputs that persist, return or show their value.
- **HTTP Endpoint limits**: request size and upload limits checked before the workflow starts.
- **Run history**: shows variables, inputs and outputs of a run to those who may read it.

## Signs it is going wrong

- Runs become slower as the process goes on, because each step saves the same large value again.
- A token or a key can be read in the history of a run.
- An address in a log line contains a key.
- A variable of a free-form type holds the full request from start to end.
- A bank account number is visible in the inputs of a step that does not use it.
- A request with a large file is refused and nobody knows which limit applied.

## Checks

- [ ] No variable holds a document, a file or a full answer that only one step uses.
- [ ] Documents are passed between workflows as references.
- [ ] No variable, input, header, address or script holds a credential, a token or a key.
- [ ] Every credential is a secret binding or comes from a connection.
- [ ] Inputs that take personal data are marked sensitive by their activity.
- [ ] Personal data in variables is limited to what a later decision or step reads.
- [ ] Upload limits are set on every endpoint that takes files.
