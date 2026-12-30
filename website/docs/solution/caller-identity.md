# Use the caller's identity in the process

## Problem

Many business rules depend on who asks. An intermediary may change the policies of its own customers, and of no other customers. A request from the customer portal gets a different next step than a request from the back office. The process tells one partner the result by call-back, and does not tell another partner.

The process must know something about the caller. Often, the process gets only the token of the caller. A workflow that opens the token reads claims with names that belong to the identity provider. That workflow breaks when the provider changes. It also keeps a credential in the run. The rule itself, "an intermediary may only change its own customers' policies", goes into a script, and the business cannot read it there.

## What Elsa 4 does for you

- The host removes the Authorization, Cookie and API-key headers of a request before the workflow can read the request. A workflow cannot open a token.
- Before the workflow runs, a [standalone trigger](../glossary.md#standalone-trigger) for HTTP with **Source access** "Authenticated caller" refuses a caller who is not signed in. It does not check permissions. The policy on an HTTP Endpoint checks them. See [Control who may start, act, see and change](control-access.md).
- Workflow inputs have types, and an input can be required. On a start through the runtime API, a standalone trigger, a Test Run or **Dispatch Workflow**, the host refuses a start without a required input.

Elsa does not do this for you: the host does not tell the workflow who the caller is in business terms. Code that has seen the authenticated caller must set that fact.

## Practice

**A token carries two kinds of claim, and they go to two places. The policy on the endpoint uses the claims about what the caller may do, and these claims never reach the workflow. The claims about who the caller is reach the workflow as named business facts, never as a token or as raw claims. A rule that depends on those facts is a business decision, and the diagram shows it.**

For example, in an insurance company:

```mermaid
flowchart LR
    I[Intake establishes caller facts:<br/>party, channel] --> C{May this caller<br/>change this insurance policy?}
    C -->|Yes| A[Apply change]
    C -->|No| R[Reject: not your insurance policy]
```

| Kind of claim | Examples | Used by | Reaches the workflow? |
|---|---|---|---|
| What the caller may do | Roles, scopes, groups | The policy on the endpoint. See [Control who may start, act, see and change](control-access.md) | Never |
| Who the caller is, in business terms | The identifier of the calling party | The process, as a declared input | Yes, as a business value with a business name |

## Why

The workflow declares the facts as its inputs, with business names:

| Fact | Meaning | Example |
|---|---|---|
| Calling party | The organisation or person that sends the request | Intermediary 4711 |
| Channel | The way that the request arrives | Portal, partner API, back office |

A role is not a fact. Roles decide access, and the host decides access before the workflow runs. The process may need more information about a party, such as whether the party is an intermediary. Then the process gets that information by the calling party.

- **Claim names belong to the identity provider.** A workflow that reads them breaks when the provider changes.
- **A token in a run is a credential in storage.** The host keeps the token with the run. Each person who may inspect values can read it.
- **Access and business rules are different questions.** The host answers "May this caller submit changes" before the run. "May this caller change this insurance policy" needs the insurance policy, so the process answers it. The insurance policy is an example.
- **Nobody can review a rule in a script.** As a decision in the diagram, the business can read the rule.
- **A fact that the caller writes in the request proves nothing.** The caller can write anything.

## Rules

1. **The workflow declares which caller facts it needs**, and no more. Most processes need one: the calling party.
2. **One mapping in one place sets the facts from the authenticated caller.** For each fact, the mapping holds the name of the fact and the claim that the fact comes from. A field in the request body that says who the caller is, is not a fact. The caller wrote it.
3. **Roles stay outside the workflow.** No workflow selects a path by a role, a scope or a group. The grant on the trigger checks those.
4. **"May this caller do this to this item" is a business decision.** It has a named question, a table that a domain expert can read, and a rejection as its "no". It is not an access check and it is not a failure. See [Keep decision rules out of the flow](../best-practices/keep-rules-out-of-the-flow.md).
5. **The process calls other systems as itself**, through its [connection](../glossary.md#connection). It does not send the caller's credentials to them.

## In the workflow

1. With the domain expert, list the caller facts that the process needs. Add them to the access matrix of the process. See [Control who may start, act, see and change](control-access.md).
2. Declare each fact as a typed input of the workflow. Give it the business name.
3. Give the list of facts to the platform team. The platform team maps each fact to a claim. The entry point fills the inputs. Do not map the facts from the request body. You never need the name of a claim.
4. If a rule depends on the caller, draw it as a decision:
   - a single comparison, such as "is the calling party the policy's intermediary?", is an **If**. Use that question as its label;
   - a rule with several inputs is a [decision table](../glossary.md#decision-table). Evaluate it with **Evaluate Decision**. Examples of such inputs are the kind of party, the product and the kind of change. First, get the kind of party by the calling party. See [Keep decision rules out of the flow](../best-practices/keep-rules-out-of-the-flow.md).
5. Connect the "no" to a business path with its own [outcome](../glossary.md#outcome), for example **Not allowed for this caller**. The caller gets a business answer. See [Separate refusals, exceptions and failures](../best-practices/refusals-exceptions-failures.md).
6. If the behaviour differs per party, get it by the calling party from a decision table or a registry. An example is how the process reports the result. Do not write the name of the party in a condition. See [Split a large process](../best-practices/split-a-process.md).
7. Pass a caller fact to a sub-process only when that sub-process decides on it.
8. If the business must show later who asked, add a step that writes the calling party to the business record. See [Record evidence and measure results](../best-practices/evidence-and-measures.md).
9. A run that a schedule or an event starts has no caller. Give such a process a fixed, named party, for example "Nightly renewal". Then the same decisions work.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| One mapping from claim to caller fact, for example "calling party" from the claim that holds the party's identifier | Host setting | A workflow input has the name token, claims, user or headers. Or a workflow engineer asks how to read a claim |
| An entry point that authenticates the caller and gives the caller facts to the workflow as its declared inputs. The caller cannot set the facts itself | Trigger | Several workflows start with the same steps to know which partner calls. Or a workflow trusts a field in the request that names the caller |
| A look-up of the calling party in a registry of parties, with what differs per party: the kind of party, how to report, which products | Activity | A script gets the per-party settings, or a condition contains the name of a partner |
| One connection per system that the process calls, with rights that fit what the process does | Connection | A variable holds a token, or a step forwards a token to another system |
| For a system that must know the end user: an activity that takes the calling party as a business input | Connector activity | A step sends the credentials of the caller to another system |

The entry point can be a small API in front of the trigger, a gateway that the host trusts, or your own trigger source. In each case, the entry point authenticates the caller. It is the only place that changes identity into facts. See [Catalogue of building blocks](../best-practices/building-blocks.md).

## Elsa 4 capabilities used

- **Typed, required workflow inputs**: hold the caller facts.
- **Standalone HTTP trigger**: the entry point that the trusted intake calls. Its source access is authenticated. It maps values from the request to the inputs.
- **[Evaluate Decision](../reference/activities/decisions/evaluate-decision.md)**: evaluates a decision table on caller facts.
- **Evaluate Decision on every start**: the step runs in a run that an HTTP Endpoint, an Event, a schedule, a standalone trigger or **Dispatch Workflow** starts. *Not yet run by the default host.*
- **Evaluate Decision inputs from run data**: a decision input that comes from a variable, a step result or an expression. The host takes a literal or an unprotected workflow input. *Not yet run by the default host.*
- **Outcomes**: carry the business rejection.
- **Connections**: give the process its own identity toward other systems.
- **[HTTP Endpoint authorization](../reference/activities/http/http-endpoint.md)**: Authorize and Policy check the caller on the endpoint.
- **Credential headers removed**: the headers Authorization, Proxy-Authorization, Cookie, Set-Cookie and X-Api-Key never reach the workflow. Other headers and query parameters do.

## Checks

- [ ] The workflow declares each caller fact that it uses as a typed input with a business name.
- [ ] No input has the name token, claims, user or headers.
- [ ] No input, variable or expression holds a token, a claim set or request headers.
- [ ] No script searches for a claim by its name.
- [ ] No workflow selects a path by a role, a scope or a group.
- [ ] No mapping takes a caller fact from the request body.
- [ ] Every rule that depends on the caller is an If or a decision table with a question as its label.
- [ ] A caller who is not allowed gets a business answer through a declared outcome.
- [ ] No condition contains the name of a calling party.
- [ ] Calls to other systems use the connection of the process, not the credentials of the caller.
- [ ] A process that a schedule or an event starts has a named party of its own.
