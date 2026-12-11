# Extending the toolbox

A workflow is drawn from what is in the toolbox. When the toolbox lacks something, workflow engineers draw around the gap: a script that builds an address, a reusable activity that wraps one call, a token in a variable. The diagram grows and starts to depend on details that change. The better answer is a building block: something that is built once, outside the diagram, and used from it by name.

This page is for the workflow engineer. It says which kinds of building block exist, how to tell that you need one, and what to say when you ask for one. The platform team builds them; [Building capabilities](../solution/building-capabilities.md) is their side of the same story. In many organisations the platform team are .NET engineers. An organisation can also let workflow engineers build building blocks themselves, through a reviewed pipeline. The kinds and the rules stay the same.

## The kinds of building block

| Kind | What you see in the designer | You need one when |
|---|---|---|
| **Activity** | A step in the toolbox with business inputs, a result and named outcomes, such as "Validate application" | A technical step is drawn as several boxes, or the same script appears in several workflows |
| **Connector activity** | An activity that calls another system, such as "Get policy". It has a connection to pick and business inputs | The same call to a system is drawn twice, or a call needs more than an address and a body |
| **Connection** | A name in a pick list on a step, such as "Policy administration" | An address, a token or a password would otherwise be typed into a step or a variable |
| **Host function** | A function you call in an expression under a namespace, such as a named setting | A script reads a block of settings and takes it apart |
| **Script library** | Shared functions you call in expressions under a namespace | The same helper function is copied into several scripts |
| **Pick list** | A drop-down on an input, such as product codes | A value is typed by hand and a typo would only show at run time |
| **Decision activity** | A step whose outcomes are the business answers of a decision that a table cannot hold | A decision is made in a script, or by a service that returns only yes or no |
| **Undo activity** | The reverse of a step that writes, used in a compensation scope | A completed write must be undone when a later step fails |
| **Trigger** | A way into the workflow: an HTTP route, an event, a schedule | A process starts from a technical step instead of a business event |
| **Permission** | A name chosen on an endpoint or a user task, held by roles | Access depends on a check drawn in the workflow |
| **Setting** | A named value read by a host function, such as a deadline period | A constant that the business may change is typed into a step |

Some building blocks are not in the toolbox but around the process:

| Kind | What it is | You need one when |
|---|---|---|
| **Service** | An ordinary service or API, outside the engine | The work is a query or a calculation that holds no procedure |
| **Host setting** | A setting of the Elsa host, such as how long run history is kept or the reply deadline of HTTP endpoints | Every workflow would otherwise have to handle it on its own |
| **Agreement** | A written agreement with the owner of another system or with callers: fields, answers, keys, versions | A workflow relies on how another party behaves |
| **Report** | A view, export or alert over runs or business records | Someone must see across many runs, not inside one |
| **Check in the pipeline** | A check that runs on every change to the workflows, before they are published | A rule can be checked by a script instead of by a reviewer |

Each page of this guide lists its building blocks in a table with these kinds, and says when you need each one.

## How to ask for one

Ask in the words of the process, not of the code. Give:

1. **The business name**: what the step does for the business. For example, "Get policy", not "Call policy API".
2. **The inputs**: the business values the step receives, with their types. No addresses, no credentials.
3. **The result**: the fields the process uses afterwards.
4. **The outcomes**: the answers the process acts on, each with a name. "Found" and "Not found". Not "200" and "404".
5. **The failures**: what can go wrong that is not a business answer. These become [faults](../glossary.md#fault), not outcomes.
6. **Whether it writes**: a step that changes another system must be safe to repeat, and may need an undo activity.
7. **Where it is used**: the workflows and steps that will use it, so the platform team can test against them.

A prototype drawn with built-in activities is a good start. It shows the call, the data and the answers, and it can be replaced by the building block later.

## A worked example: Get policy

**The need.** In an insurance company, a change request process must read the policy before it checks the change. The workflow engineer has no "Get policy" activity.

**First, a prototype.** The workflow engineer draws the call with **Send HTTP Request**:

- **Connection**: "Policy administration", picked from the list. The platform team has set it up with the address and credentials for each environment, so the step holds neither.
- **Expected status codes**: 200 and 404, each with its own outcome.
- **Timeout**: 10 seconds.
- **Failed**, **Timeout** and **Unmatched status code** connected, not left open.

This runs. But it shows HTTP status codes instead of business answers, and a second workflow that needs the policy would draw it again.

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

**What the platform team builds.** A connector activity "Get policy" that declares an HTTP connection as its input, so that the workflow engineer picks "Policy administration" on the step. It sends the request, maps the answer to the typed result, turns 404 into the outcome "Not found", and reports anything else as a fault. They test it against an in-memory connection and publish it with version 1.0.0.

**Using it.** The workflow engineer replaces the prototype with one step, "Get policy", connected by **Found** and **Not found**. The connection is still picked by name, so the same workflow runs against test and production. The diagram now reads as the business procedure:

```mermaid
flowchart LR
    A[Receive change request] --> B[Get policy]
    B -->|Found| C[Check change is allowed]
    B -->|Not found| D[Reject: unknown policy]
```

A connector activity with a connection input is *not yet run by the default host*. The example shows the design; the default host refuses to publish such a workflow today.

**Later.** When policy administration adds a field, the platform team releases "Get policy" 1.1.0. Every published workflow uses it the next time the step runs, because 1.1.0 is compatible with 1.0.0. When an input must change its meaning, they release 2.0.0 next to 1.x, and each workflow moves when it is changed and published again. See [Keep the contracts a workflow depends on stable](keep-contracts-stable.md).

## Signs in existing workflows

These shapes in an existing workflow mean that a building block is missing:

- A reusable activity with a technical name and no business decision. It has a fixed input and output, many callers, and callers pass it the same constant every time. It stands in for an activity.
- The same script in several workflows. It stands in for a host function or a script library.
- A script that reads settings and takes them apart. It stands in for a named setting.
- An address, a token or a password in a variable. It stands in for a connection.
- A decision that reads a flag a script produced. It stands in for a decision table or a decision activity.
- A block that is copied after every step. It stands in for something the engine or a scope does once.

Each one removed takes boxes out of every diagram that had it.
