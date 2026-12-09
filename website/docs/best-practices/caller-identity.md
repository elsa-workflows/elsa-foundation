---
id: caller-identity
title: Use the caller's identity in the process
principles: [routing-and-criteria-together, pass-data-narrowly, configuration-is-named, failure-and-rejection-differ]
capabilities: [workflow-inputs, standalone-http-trigger, decisions, evaluate-decision, connections, outcomes]
evidence: field
---

# Use the caller's identity in the process

## Problem

Many business rules depend on who is asking. An intermediary may change the policies of its own customers and nobody else's. A request from the customer portal gets a different follow-up than one from the back office. One partner is informed of the result by call-back, another is not.

The process needs to know something about the caller. What it tends to get is the caller's token. A workflow that takes a token apart reads claims whose names belong to the identity provider, breaks when that provider changes, and keeps a credential in the run. The rule itself, "an intermediary may only change its own customers' policies", ends up in a script where the business cannot read it.

## Practice

**A token carries two kinds of claim, and they go to two places. Claims about what the caller may do are used by the endpoint's policy and never reach the workflow. Claims about who the caller is reach the workflow as named business facts, never as a token or raw claims. A rule that depends on those facts is a business decision, visible in the diagram.**

| Kind of claim | Examples | Used by | Reaches the workflow? |
|---|---|---|---|
| What the caller may do | Roles, scopes, groups | The policy on the endpoint. See [Control who may start, act, see and change](control-access.md) | Never |
| Who the caller is, in business terms | The identifier of the calling party | The process, as a declared input | Yes, as a business value with a business name |

```mermaid
flowchart LR
    I[Intake establishes caller facts:<br/>party, channel, role] --> C{May this caller<br/>change this policy?}
    C -->|Yes| A[Apply change]
    C -->|No| R[Reject: not your policy]
```

The facts are declared inputs of the workflow, with business names:

| Fact | Meaning | Example |
|---|---|---|
| Calling party | The organisation or person the request is from | Intermediary 4711 |
| Channel | How the request came in | Portal, partner API, back office |
| Business role | The role the caller has for this process | Intermediary, policyholder, underwriter |

Four rules follow:

1. **The workflow declares which caller facts it needs**, and no more. Most processes need one: the calling party.
2. **Facts are established from the authenticated caller, by a mapping that is configured in one place**: the fact's name, and the claim it comes from. A field in the request body that says who the caller is, is not a fact. The caller wrote it.
3. **"May this caller do this to this item" is a business decision** with a named question, a table a domain expert can read, and a rejection as its "no". It is not an access check and it is not a failure.
4. **The process calls other systems as itself**, through its connection. It does not pass the caller's credentials on.

## In the workflow

1. List the caller facts the process needs, with the domain expert. Add them to the access matrix of the process. See [Control who may start, act, see and change](control-access.md).
2. Declare each fact as a typed input of the workflow. Give it the business name.
3. Give the .NET engineer the list of facts. The .NET engineer maps each fact to a claim and has the entry point fill the inputs. You do not map them from the request body, and you never need the name of a claim.
4. Where a rule depends on the caller, draw it as a decision:
   - a single comparison, such as "is the calling party the policy's intermediary?", is an **If** labelled as that question;
   - a rule with several inputs, such as party type, product and kind of change, is a decision table evaluated with **Evaluate Decision**. See [Make a business decision](decide.md).
5. Connect the "no" to a business path with its own outcome, for example **Not allowed for this caller**. The caller gets a business answer. See [Tell failure from rejection](fail-and-reject.md).
6. Where behaviour differs per party, such as how the result is reported, look it up by the calling party in a decision table or a registry. Do not write the party's name in a condition. See [Vary behaviour per product or party](vary-per-product.md).
7. Pass a caller fact to a sub-process only when that sub-process decides on it.
8. When the business must be able to show later who asked, write the calling party to the business record as a step. See [Leave a business audit trail](audit-trail.md).

For a run that a schedule or an event starts there is no caller. Give such a process a fixed, named party, for example "Nightly renewal", so that the same decisions work.

## Provided by the .NET engineer

| What | Why |
|---|---|
| One mapping from claim to caller fact, for example "calling party" from the claim that holds the party's identifier | So the claim's name is in one place, and a change at the identity provider is one change |
| An entry point that authenticates the caller and passes the caller facts to the workflow as its declared inputs | The engine removes credential headers before a workflow sees a request, so the facts must be set by code that has seen the authenticated caller |
| The mapping from what the identity provider says about a caller to the business facts: which party, which role | So names from the identity provider never reach a workflow |
| A guarantee that the facts cannot be set by the caller | An intake that copies them from the request body has moved the problem, not solved it |
| A registry of calling parties with what differs per party: how to report, which products | So per-party behaviour is data |
| One connection per system the process calls, with rights that fit what the process does | The process acts as itself toward other systems |
| For a system that must know the end user: an activity that takes the calling party as a business input | So the user travels as data, not as a forwarded credential |

The entry point can be a small API in front of the trigger, a gateway that the host trusts, or a trigger source of your own. Whichever it is, it sits where the caller is authenticated, and it is the only place that turns identity into facts.

Signs that something is missing:

- A workflow input is called token, claims, user or headers.
- A process engineer asks how to read a claim in an expression.
- The same lookup "which partner is this" is done at the start of several workflows.
- A request contains a field that states the caller's own identity or role, and a workflow trusts it.

## Elsa 4 capabilities used

- **Typed, required workflow inputs**, for the caller facts.
- **Standalone HTTP trigger** with authenticated source access and input mappings from the request, for the entry point that the trusted intake calls.
- **Decisions and Evaluate Decision**, for rules on caller facts.
- **Outcomes**, for the business rejection.
- **Connections**, for the identity the process uses toward other systems.

The engine keeps credentials away from the workflow: the Authorization, Cookie and API-key headers of a request are removed before the workflow can read it.

## Signs it is going wrong

- A script takes a token apart, or looks for a claim by name.
- A workflow reads a role or a scope and branches on it. That rule belongs in the endpoint's policy.
- A condition contains the name of a partner or a customer.
- A caller who asks for someone else's policy gets a server error, or gets the policy.
- A credential or a token is stored in a variable or forwarded to another system.
- The rule about who may do what to which item exists only in an authorization policy name.

## Checks

- [ ] The workflow declares each caller fact it uses as a typed input with a business name.
- [ ] No input, variable or expression holds a token, a claim set or request headers.
- [ ] No workflow branches on a role, a scope or a group; those are checked by the endpoint's policy.
- [ ] Every caller fact is set by the entry point and cannot be set from the request body.
- [ ] Every rule that depends on the caller is an If or a decision table labelled as a question.
- [ ] A caller who is not allowed gets a business answer through a declared outcome.
- [ ] No condition contains the name of a calling party.
- [ ] Calls to other systems use the process's connection, not the caller's credentials.
- [ ] A process that a schedule or an event starts has a named party of its own.
