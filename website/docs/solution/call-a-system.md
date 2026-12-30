# Call another system

## Problem

A step in the process needs data from another system. For example, the step needs a policy from the policy administration, a premium from a calculation service, or a document from an archive.

The business step is one line: "Get policy". The technical work behind that line is larger. The workflow must get the address and a token, send the request, wait, read the answer, and act on a failure.

The quick way puts that work in the workflow. Then each call to a system adds five to ten steps that tell nothing about the process. Examples are "Find address", "Get token", "Send", "Check status" and "Set result". A variable keeps a token. Three workflows call the same system in three different ways. A caller must read the content of the result to know if the call was successful.

## What Elsa 4 does for you

- A named [connection](../glossary.md#connection) holds the credentials of a system and the hosts that they may go to. The step gives the full URL. The host reads the connection when it sends the request.
- A secret store keeps the credentials. The run never holds the value. The host masks it in the faults and incidents that it records, and Send HTTP Request masks it in its answer.
- **Send HTTP Request** sends the [operation key](../glossary.md#operation-key) of the step in the `Idempotency-Key` header, unless the step sets that header. The other system must still check it.
- **Send HTTP Request** gives each expected status code its own outcome. For all other answers, it has the outcomes **Failed**, **Timeout**, **Unmatched status code** and **ResponseTooLarge**.
- If a call has no timeout, the timeout is 60 seconds.

Elsa does not do this for you: **Send HTTP Request** does not send a request again after a failure or a timeout.

## Practice

**Use one activity for each business operation on a system. The workflow gives that activity business inputs only.**

For example, in an insurance company:

```mermaid
flowchart LR
    A[Receive change request] --> B[Get policy]
    B -->|Found| C[Check change is allowed]
    B -->|Not found| D[Reject: unknown policy]
```

| Situation | Use |
|---|---|
| The toolbox has an activity for the operation | That activity, with business inputs |
| You need the call once, and its request needs only an address and a body | **Send HTTP Request** with a connection that does not use OAuth 2 |
| You need the same call a second time, or its request needs more than an address and a body | A connector activity. Ask for it |

## Why

- **The diagram shows the business procedure.** A step such as "Get policy" is a step that the business uses. The business does not use steps such as "Get address" and "Get token".
- **The run does not keep credentials.** The host stores each variable with the run, so a token in a variable is in each run. The host reads the connection when it sends the request, so the workflow never holds the credentials.
- **You write each call once.** When the system changes, you change one activity. You do not change each workflow that calls the system.
- **The caller acts on answers, not on content.** Outcomes with business names tell the caller what happened. A caller that reads a status field must do that check in each workflow.

## Rules

1. **Give the activity a name for what the business gets**, not a name for the protocol. For example, use "Get policy", not "Send GraphQL query".
2. **The address and the credentials come from a named connection.** They are never inputs for the workflow engineer. They are never values in variables, headers or addresses.
3. **The outcomes are the answers that the business can act on.** "Found" and "Not found" are outcomes. "The system did not answer" is a technical failure, not an outcome. It is a [fault](../glossary.md#fault). See [Separate refusals, exceptions and failures](../best-practices/refusals-exceptions-failures.md).
4. **Use Send HTTP Request for a call that you need once.** When you need the same call a second time, ask for an activity.
5. **Do not put one call alone into a reusable activity.** A [reusable activity](../glossary.md#reusable-activity) contains business steps. A reusable activity with only one call does the work of a connector activity. See [Extending the toolbox](extending-the-toolbox.md).
6. **Use the declared result.** Read the fields that you need at the step that needs them. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## In the workflow

1. Find an activity for the operation in the toolbox. If the toolbox has one, use that activity. Give it the business inputs.
2. If the toolbox has no activity and you need the call once, use **Send HTTP Request**:
   - Select a **Connection**. Do not put a token or a key in the headers.
   - In **Expected Status Codes**, write the codes that the workflow acts on. Each code gets its own outcome.
   - Set a **Timeout** that is correct for the step. If you do not set a timeout, the timeout is 60 seconds.
   - Connect the outcomes **Failed**, **Timeout**, **Unmatched status code** and **ResponseTooLarge**. Do not leave an outcome without a next step.
   - If the business has no path of its own for these outcomes, connect them to a **Fault**. Give the Fault a code and a category.
3. If you need the same call a second time, ask for an activity. Also ask for an activity if the request needs more than an address and a body. Use the Send HTTP Request step as the example when you ask.
4. Keep the result as the system returns it. Read the fields that you need at the step that needs them. Do not copy the full response into many variables.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| "Get policy" and one activity for each business operation on a system | Connector activity | The same Send HTTP Request, with the same settings, is in more than one workflow. Or a request needs more than an address and a body |
| An activity that replaces a reusable activity with only one call | Connector activity | A reusable activity has a fixed technical input and output, no business decision and many callers. All callers give it the same constant, such as the name of the system |
| Outcomes with the names of the business answers, and a fault when the system is not available or gives an answer outside its contract | Connector activity | A caller reads the content of the result to know if the call was successful |
| A named connection for each system, in each environment | Connection | Without it, a person types an address, a token or a key into a step, a header or a variable. Or a script makes an address or reads credentials |
| Connections and secret resolution composed in the host | Host setting | A step faults because no connection applicator or secret store is composed |
| Credentials in the secret store, with a reference from the connection | Host setting | A definition or a run contains a credential |

When you ask for a connector activity, give its business name, inputs, result, outcomes and failures. Also say if it writes data, and which workflows use it. [Extending the toolbox](extending-the-toolbox.md) shows the full example for "Get policy". The example starts with a Send HTTP Request step and ends with the finished activity. [Building capabilities](../solution/building-capabilities.md) shows how the platform team builds the activity.

## Elsa 4 capabilities used

- **Connections**: named connections that hold the credentials. The host reads them when it sends the request.
- **Secrets**: A secret store keeps the credentials. The run never holds the value. The host masks it in the faults and incidents that it records, and Send HTTP Request masks it in its answer.
- **OAuth 2 on a connector activity**: the connection uses client credentials. It gets a new token when necessary. The host must have the OAuth 2 module, which the default host does not include.
- **OAuth 2 on Send HTTP Request**: Send HTTP Request with an OAuth 2 connection. *Not yet run by the default host.*
- **[Send HTTP Request](../reference/activities/http/send-http-request.md)**: it uses a connection, the expected status codes and a timeout. Without expected status codes, its outcomes are Done, Failed, Timeout and ResponseTooLarge. With expected status codes, each code is an outcome and Unmatched status code replaces Done.
- **Connector activity with a connection input**: one activity for each business operation on a system. You select the connection on the step.

## Checks

- [ ] No variable contains a credential, a token or a key.
- [ ] No input, header or address contains a credential, a token or a key.
- [ ] Each Send HTTP Request has a connection.
- [ ] Each Send HTTP Request has a Timeout, or its step description says that the default timeout of 60 seconds is correct.
- [ ] On each Send HTTP Request, the Failed, Timeout, Unmatched status code and ResponseTooLarge outcomes go to a next step.
- [ ] No reusable activity contains only one call and nothing more.
- [ ] No script makes an address from configuration.
- [ ] No two workflows contain a Send HTTP Request with the same connection and the same address.
- [ ] No step after a call reads a field of the result to know if the call was successful.
