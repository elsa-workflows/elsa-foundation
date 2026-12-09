---
id: call-a-system
title: Call another system
principles: [diagram-is-the-procedure, activity-is-a-technical-capability, configuration-is-named]
capabilities: [connections, secrets, send-http-request, connector-activity]
evidence: field
---

# Call another system

## Problem

A step in the process needs something from another system: a policy from the policy administration, a premium from a calculation service, a document from an archive.

The business step is one line: "get the policy". The technical work behind it is not: find the address, authenticate, send, wait, read the answer, deal with a failure. If that work is drawn in the workflow, every call adds five to ten boxes that say nothing about the process.

## Practice

**One activity per business operation on a system. The workflow gives it business inputs and nothing else.**

```mermaid
flowchart LR
    A[Receive change request] --> B[Get policy]
    B -->|Found| C[Check change is allowed]
    B -->|Not found| D[Reject: unknown policy]
```

"Get policy" is an activity in the toolbox. Its only input here is the policy number. It knows which system to call and how.

Three rules follow:

1. **The activity is named after what the business gets**, not after the protocol. "Get policy", not "Send GraphQL query".
2. **The address and the credentials come from a named connection.** They are never inputs that the process engineer fills in, and never values in workflow variables.
3. **The outcomes are the answers the business can act on.** "Found" and "Not found" are outcomes. "The system did not answer" is a technical failure, not an outcome; see [Tell failure from rejection](fail-and-reject.md).

## In the workflow

1. Look in the toolbox for an activity that performs the operation. If it exists, use it and fill in the business inputs.
2. If it does not exist and you need the call once, use **Send HTTP Request**:
   - Select a **Connection**. Do not put a token or key in the headers.
   - Set **Expected status codes** to the codes you act on. Each gets its own outcome.
   - Set a **Timeout** that fits the step. Without one the call is given 60 seconds.
   - Connect the outcomes **Failed**, **Timeout** and **Unmatched status code**. Do not leave them open.
3. If you need the same call a second time, or the call needs more than an address and a body, stop and ask for an activity. See the signs below.
4. Keep the result as returned. Take the fields you need where you need them; do not copy the whole response into several variables.

## Provided by the .NET engineer

A **connector activity** for each operation the process engineers need.

| Aspect | What to provide |
|---|---|
| Name | The business operation: "Get policy", "Calculate premium" |
| Inputs | Business values only, typed. Put the common ones in the Essential tier and rarely used ones in Optional or Setting |
| Connection | Declared on the activity, bound to a named connection of the right type |
| Result | A typed result with the fields the process uses |
| Outcomes | Declared on the activity, one per answer the business acts on |
| Failure | A fault with a stable code and category when the system cannot be reached or answers outside its contract |
| Tests | Unit tests with in-memory connections and secrets |

Start from the connector template (`dotnet new elsa-connector`). It gives a package with an activity based on `ConnectorActivity<TResult>`, which applies the bound connection to the request the same way Send HTTP Request does, and a test project that uses `ConnectorHarness`.

Signs that an activity is missing:

- A reusable workflow exists only to wrap one call. It has a fixed technical input and output, no business decision, and many callers.
- Callers pass the same constant into it every time, such as the name of the system.
- A script assembles an address or reads credentials.
- The same Send HTTP Request, with the same settings, appears in more than one workflow.

## Elsa 4 capabilities used

- **Connections**: named connections with their credentials, resolved by the host when the call runs.
- **Secrets**: credentials stay in a secret store and are masked in logs, outputs and errors.
- **OAuth 2**: client credentials with refresh, handled by the connection.
- **Send HTTP Request**: connection, expected status codes, timeout, and the outcomes Done, Failed, Timeout, Unmatched status code and ResponseTooLarge.
- **Connector SDK**: `ConnectorActivity<TResult>`, the connector template and the test harness.

## Signs it is going wrong

- A diagram shows "look up address", "get token", "send", "check status", "set result" around every call.
- A workflow variable holds a token, a password or a client secret.
- The same system is called in three different ways in three workflows.
- A caller has to check the content of the result to find out whether the call worked.

## Checks

- [ ] No credential, token or key is in a variable, an input, a header or an address.
- [ ] Every Send HTTP Request has a connection, a timeout and connected failure outcomes.
- [ ] No reusable workflow exists only to wrap one call.
- [ ] No script builds an address from configuration.
- [ ] Every call to another system that occurs twice is an activity.
