# Extending the toolbox

The workflow engineer draws a workflow from what is in the toolbox. When the toolbox does not have a part, workflow engineers draw steps around the gap. Examples are a script that makes an address, a reusable activity that contains one call, and a token in a variable. The diagram grows and starts to depend on details that change. The better answer is a building block. The platform team builds it once, outside the diagram, and the diagram uses it by name.

This page is for the workflow engineer. It tells you:

- Which kinds of building block exist.
- How to know that you need one.
- What to say when you ask for one.

The platform team builds building blocks. [Building capabilities](building-capabilities.md) gives their side of the same story. In many organisations, the platform team are .NET engineers. An organisation can also let workflow engineers build building blocks themselves, through a reviewed pipeline. The kinds and the rules stay the same.

## The kinds of building block

| Kind | What you see in the designer | You need one when |
|---|---|---|
| **Activity** | A step in the toolbox with business inputs, a result and named outcomes, such as "Validate application" | The diagram shows a technical step as several steps, or the same script is in several workflows |
| **Connector activity** | An activity that calls another system, such as "Get policy". It has a connection to select and business inputs | Two diagrams show the same call to a system, or a call needs more than an address and a body |
| **Connection** | A name in a pick list on a step, such as "Policy administration" | Without it, a workflow engineer types an address, a token or a password into a step or a variable |
| **Host function** | A function you call in an expression under a namespace, such as a named setting | A script reads a block of settings and divides it into parts |
| **Script library** | Shared functions you call in expressions under a namespace | Several scripts contain a copy of the same helper function |
| **Pick list** | A drop-down on an input, such as product codes | A person types a value by hand, and a typo shows only when the step runs |
| **Decision activity** | A step whose outcomes are the business answers of a decision that a table cannot hold | A script makes a decision, or a service makes it and returns only yes or no |
| **Undo activity** | The reverse of a step that writes, for use in a compensation scope, which the default host does not run yet | When a later step fails, a workflow must undo a completed write |
| **Trigger** | A way into the workflow: an HTTP route, an event, a schedule | A process starts from a technical step, not from a business event |
| **Permission** | A name that roles hold, and that you select on an endpoint as `Elsa.Permission:<name>` | Access depends on a check in the diagram |
| **Setting** | A named value that a host function reads, such as a deadline period | A step contains a typed constant that the business may change |

Some building blocks are not in the toolbox. They are around the process:

| Kind | What it is | You need one when |
|---|---|---|
| **Service** | An ordinary service or API, outside the host | The work is a query or a calculation that holds no procedure |
| **Host setting** | A setting of the Elsa host, such as how long the host keeps run history, or the reply deadline of HTTP endpoints | Without it, each workflow must act on it alone |
| **Agreement** | A written agreement with the owner of another system or with callers: fields, answers, keys, versions | A workflow depends on the behaviour of another party |
| **Report** | A view, export or alert over runs or business records | Someone must see across many runs, not inside one |
| **Check in the pipeline** | A check that runs on every change to the workflows, before you publish them | A script can check a rule, so a reviewer does not have to |

The pages of this section list their building blocks in a table with these kinds. The table says when you need each one. [Building capabilities](building-capabilities.md) has the same table for the modelling practices.

## How to ask for one

Ask in the words of the process, not in the words of the code. Give:

1. **The business name**: what the step does for the business. For example, "Get policy", not "Call policy API".
2. **The inputs**: the business values the step receives, with their types. No addresses, no credentials.
3. **The result**: the fields that the process uses after the step.
4. **The outcomes**: the answers that the process acts on, each with a name. "Found" and "Not found". Not "200" and "404".
5. **The failures**: the problems that are not a business answer. These become [faults](../glossary.md#fault), not outcomes.
6. **Whether it writes**: a step that changes another system must be safe to repeat. It may need an undo activity.
7. **Where you use it**: the workflows and steps that are to use it. The platform team tests the building block against them.

A prototype with built-in activities is a good start. It shows the call, the data and the answers. Later, the building block replaces it.

## A worked example: Get policy

**The need.** For example, in an insurance company, a change request process must read the policy before it checks the change. The workflow engineer has no "Get policy" activity.

**First, a prototype.** The workflow engineer draws the call with **Send HTTP Request**:

- **Connection**: "Policy administration", selected from the list. The platform team configured it with the address and credentials for each environment. Thus the step holds neither.
- **Expected Status Codes**: 200 and 404, each with its own outcome.
- **Timeout**: 10 seconds.
- **Failed**, **Timeout**, **Unmatched status code** and **ResponseTooLarge**: connected, not open.

This works. But it shows HTTP status codes, not business answers. A second workflow that needs the policy must draw it again.

**The request.** The workflow engineer asks for:

| | |
|---|---|
| Business name | Get policy |
| Inputs | Policy number (text) |
| Result | Policy number, product, start date, status, insured amount |
| Outcomes | Found, Not found |
| Failures | Policy administration does not answer, or answers outside its contract |
| Writes | No |
| Used in | Change request, Claim intake |

**What the platform team builds.** The platform team builds a connector activity "Get policy". The activity declares an HTTP connection as its input. Thus the workflow engineer selects "Policy administration" on the step. The activity sends the request and maps the answer to the typed result. It changes 404 to the outcome "Not found". It reports all other answers as a fault. The platform team tests it against an in-memory connection and releases it with version 1.0.0.

**The use.** The workflow engineer replaces the prototype with one step, "Get policy", connected by **Found** and **Not found**. The step still selects the connection by name. Thus the same workflow runs against test and production. The diagram now reads as the business procedure:

```mermaid
flowchart LR
    A[Receive change request] --> B[Get policy]
    B -->|Found| C[Check change is allowed]
    B -->|Not found| D[Reject: unknown policy]
```

**Later.** When policy administration adds a field, the platform team releases "Get policy" 1.1.0. Every published workflow uses it the next time the step runs, because 1.1.0 is compatible with 1.0.0. When an input must change its meaning, the platform team releases 2.0.0 next to 1.x. Each workflow moves to 2.0.0 when the workflow engineer changes it and publishes it again. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## Signs in existing workflows

These patterns in an existing workflow show that a building block is missing:

- A reusable activity with a technical name and no business decision. It has a fixed input and output and many callers. The callers give it the same constant every time. It replaces an activity.
- The same script in several workflows. It replaces a host function or a script library.
- A script that reads settings and divides them into parts. It replaces a named setting.
- An address, a token or a password in a variable. It replaces a connection.
- A decision that reads a flag from a script. It replaces a decision table or a decision activity.
- A copy of the same block after every step. It replaces work that the host or a scope does once.

When you remove one of these, each diagram that had it gets fewer steps.
