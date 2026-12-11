# Call another system

## Problem

A step in the process needs something from another system: a policy from the policy administration, a premium from a calculation service, a document from an archive.

The business step is one line: "get the policy". The technical work behind it is not: find the address, authenticate, send, wait, read the answer, deal with a failure.

The quick way draws that work in the workflow. Every call then adds five to ten boxes that say nothing about the process: "look up address", "get token", "send", "check status", "set result". A token ends up in a variable, the same system is called in three ways in three workflows, and a caller must read the content of the result to find out whether the call worked.

## What you get without doing anything

- A named [connection](../glossary.md#connection) holds the address and the credentials of a system. The host resolves it when the call runs.
- Credentials stay in a secret store. They are masked in logs, outputs and errors.
- A connection with OAuth 2 client credentials gets and refreshes its token itself.
- **Send HTTP Request** gives each expected status code its own outcome, and has the outcomes **Failed**, **Timeout**, **Unmatched status code** and **ResponseTooLarge** for the rest.
- A call without a timeout is given 60 seconds.

Not done for you: **Send HTTP Request** does not retry a call that failed or timed out.

## Practice

**One activity per business operation on a system. The workflow gives it business inputs and nothing else.**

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
| You need the call once, and an address and a body are enough | **Send HTTP Request** with a connection |
| You need the same call a second time, or the call needs more than an address and a body | A connector activity; ask for it |

## Why

- **The diagram stays the business procedure.** A step such as "Get policy" is a step the business would name. Finding an address and fetching a token are not.
- **Credentials stay out of the run.** A token in a variable is stored with every run. A connection is resolved by the host when the call runs, so the workflow never holds it.
- **One call is written once.** When the system changes, one activity changes, not every workflow that calls it.
- **The caller acts on answers, not on content.** Outcomes named after business answers tell the caller what happened. A caller that reads a status field to find out whether the call worked repeats that check everywhere.

## Rules

1. **Name the activity after what the business gets**, not after the protocol. For example, "Get policy", not "Send GraphQL query".
2. **The address and the credentials come from a named connection.** They are never inputs that the workflow engineer fills in, and never values in variables, headers or addresses.
3. **The outcomes are the answers the business can act on.** "Found" and "Not found" are outcomes. "The system did not answer" is a technical failure, not an outcome; it is a [fault](../glossary.md#fault). See [Tell failure from rejection](fail-and-reject.md).
4. **Use Send HTTP Request for a call you need once.** The second time you need the same call, ask for an activity.
5. **Do not wrap one call in a reusable activity.** A [reusable activity](../glossary.md#reusable-activity) holds business steps. One that only wraps a call stands in for a connector activity. See [Extending the toolbox](extending-the-toolbox.md).
6. **Use the declared result.** Take the fields you need where you need them. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## In the workflow

1. Look in the toolbox for an activity that performs the operation. If it exists, use it and fill in the business inputs.
2. If it does not exist and you need the call once, use **Send HTTP Request**:
   - Select a **Connection**. Do not put a token or key in the headers.
   - Set **Expected status codes** to the codes you act on. Each gets its own outcome.
   - Set a **Timeout** that fits the step. Without one the call is given 60 seconds.
   - Connect the outcomes **Failed**, **Timeout** and **Unmatched status code**. Do not leave them open. Unless the business has its own path for them, connect them to a **Fault** with a code and a category.
3. If you need the same call a second time, or the call needs more than an address and a body, stop and ask for an activity. The Send HTTP Request step is a good prototype for the request.
4. Keep the result as returned. Take the fields you need where you need them; do not copy the whole response into several variables.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| "Get policy" and one activity per business operation on a system | Connector activity | The same Send HTTP Request, with the same settings, appears in more than one workflow, or a call needs more than an address and a body |
| An activity in place of a reusable activity that wraps one call | Connector activity | A reusable activity has a fixed technical input and output, no business decision and many callers, and callers pass it the same constant every time, such as the name of the system |
| Outcomes named after the business answers, and a fault when the system cannot be reached or answers outside its contract | Connector activity | A caller checks the content of the result to find out whether the call worked |
| A named connection per system, for each environment | Connection | An address, a token or a key would otherwise be typed into a step, a header or a variable, or a script assembles an address or reads credentials |
| Credentials in the secret store, referenced by the connection | Host setting | A credential is stored in a definition or in a run |

When you ask for a connector activity, give its business name, inputs, result, outcomes, failures, whether it writes, and where it is used. [Extending the toolbox](extending-the-toolbox.md) shows this for "Get policy", from the Send HTTP Request prototype to the finished activity. [Building capabilities](../solution/building-capabilities.md) shows how the platform team builds it.

## Elsa 4 capabilities used

- **Connections**: named connections with their credentials, resolved by the host when the call runs.
- **Secrets**: credentials stay in a secret store and are masked in logs, outputs and errors.
- **OAuth 2**: client credentials with refresh, handled by the connection.
- **[Send HTTP Request](../reference/activities/http/send-http-request.md)**: connection, expected status codes, timeout, and the outcomes Done, Failed, Timeout, Unmatched status code and ResponseTooLarge.
- **Connector activity with a connection input**: an activity per business operation on a system, with the connection picked on the step.

## Checks

- [ ] No variable holds a credential, a token or a key.
- [ ] No input, header or address holds a credential, a token or a key.
- [ ] Every Send HTTP Request has a connection.
- [ ] Every Send HTTP Request has a Timeout, or its step description says that the default of 60 seconds is meant.
- [ ] Every Send HTTP Request has its Failed, Timeout and Unmatched status code outcomes connected.
- [ ] No reusable activity exists only to wrap one call.
- [ ] No script builds an address from configuration.
- [ ] No Send HTTP Request with the same connection and address appears in more than one workflow.
- [ ] No step after a call reads a field of the result to find out whether the call worked.
