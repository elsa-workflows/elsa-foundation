# Use the caller's identity in the process

## Problem

Many business rules depend on who is asking. An intermediary may change the policies of its own customers and nobody else's. A request from the customer portal gets a different follow-up than one from the back office. One partner is informed of the result by call-back, another is not.

The process needs to know something about the caller. What it tends to get is the caller's token. A workflow that takes a token apart reads claims whose names belong to the identity provider, breaks when that provider changes, and keeps a credential in the run. The rule itself, "an intermediary may only change its own customers' policies", ends up in a script where the business cannot read it.

## What you get without doing anything

- The Authorization, Cookie and API-key headers of a request are removed before the workflow can read it. A workflow cannot take a token apart.
- What the caller may do is checked before the workflow runs, by the policy on the endpoint or the grant on a [standalone trigger](../glossary.md#standalone-trigger). See [Control who may start, act, see and change](control-access.md).
- Workflow inputs are typed and can be required. A start without a required input is refused.

What is not done for you: the engine does not tell the workflow who the caller is in business terms. That fact must be set by code that has seen the authenticated caller.

## Practice

**A token carries two kinds of claim, and they go to two places. Claims about what the caller may do are used by the endpoint's policy and never reach the workflow. Claims about who the caller is reach the workflow as named business facts, never as a token or raw claims. A rule that depends on those facts is a business decision, visible in the diagram.**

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

The facts are declared inputs of the workflow, with business names:

| Fact | Meaning | Example |
|---|---|---|
| Calling party | The organisation or person the request is from | Intermediary 4711 |
| Channel | How the request came in | Portal, partner API, back office |

A role is not a fact. Roles decide access, and access is decided before the workflow runs. What the process needs to know about a party, such as whether it is an intermediary, it looks up by the calling party.

## Why

- **Claim names belong to the identity provider.** A workflow that reads them breaks when the provider changes.
- **A token in a run is a credential in storage.** It is kept with the run and can be read by whoever may inspect values.
- **Access and business rules are different questions.** "May this caller submit changes" is answered before the run. "May this caller change this insurance policy" needs the insurance policy, so the process answers it.
- **A rule in a script cannot be reviewed.** As a decision in the diagram, the business can read it.
- **A fact the caller writes in the request proves nothing.** The caller can write anything.

## Rules

1. **The workflow declares which caller facts it needs**, and no more. Most processes need one: the calling party.
2. **Facts are established from the authenticated caller, by a mapping that is configured in one place**: the fact's name, and the claim it comes from. A field in the request body that says who the caller is, is not a fact. The caller wrote it.
3. **Roles stay outside the workflow.** No workflow branches on a role, a scope or a group. Those are checked by the endpoint's policy.
4. **"May this caller do this to this item" is a business decision** with a named question, a table a domain expert can read, and a rejection as its "no". It is not an access check and it is not a failure. See [Make a business decision](decide.md).
5. **The process calls other systems as itself**, through its [connection](../glossary.md#connection). It does not pass the caller's credentials on.

## In the workflow

1. List the caller facts the process needs, with the domain expert. Add them to the access matrix of the process. See [Control who may start, act, see and change](control-access.md).
2. Declare each fact as a typed input of the workflow. Give it the business name.
3. Give the platform team the list of facts. They map each fact to a claim and have the entry point fill the inputs. You do not map them from the request body, and you never need the name of a claim.
4. Where a rule depends on the caller, draw it as a decision:
   - a single comparison, such as "is the calling party the policy's intermediary?", is an **If** labelled as that question;
   - a rule with several inputs, such as the kind of party, the product and the kind of change, is a [decision table](../glossary.md#decision-table) evaluated with **Evaluate Decision**. Look up the kind of party by the calling party first. See [Make a business decision](decide.md).
5. Connect the "no" to a business path with its own [outcome](../glossary.md#outcome), for example **Not allowed for this caller**. The caller gets a business answer. See [Tell failure from rejection](fail-and-reject.md).
6. Where behaviour differs per party, such as how the result is reported, look it up by the calling party in a decision table or a registry. Do not write the party's name in a condition. See [Vary behaviour per product or party](vary-per-product.md).
7. Pass a caller fact to a sub-process only when that sub-process decides on it.
8. When the business must be able to show later who asked, write the calling party to the business record as a step. See [Leave a business audit trail](audit-trail.md).
9. For a run that a schedule or an event starts there is no caller. Give such a process a fixed, named party, for example "Nightly renewal", so that the same decisions work.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| One mapping from claim to caller fact, for example "calling party" from the claim that holds the party's identifier | Host setting | A workflow input is called token, claims, user or headers, or a workflow engineer asks how to read a claim |
| An entry point that authenticates the caller and passes the caller facts to the workflow as its declared inputs. The caller cannot set the facts itself | Trigger | Several workflows start with the same steps that find out which partner is calling, or a workflow trusts a field in the request that states the caller's own identity |
| A look-up of the calling party in a registry of parties, with what differs per party: the kind of party, how to report, which products | Activity | Per-party settings are looked up in scripts, or a condition contains a partner's name |
| One connection per system the process calls, with rights that fit what the process does | Connection | A token is stored in a variable or forwarded to another system |
| For a system that must know the end user: an activity that takes the calling party as a business input | Connector activity | The caller's credentials are passed to another system |

The entry point can be a small API in front of the trigger, a gateway that the host trusts, or a trigger source of your own. Whichever it is, it sits where the caller is authenticated, and it is the only place that turns identity into facts. See [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **Typed, required workflow inputs**: hold the caller facts.
- **Standalone HTTP trigger**: authenticated source access and input mappings from the request, for the entry point that the trusted intake calls.
- **[Evaluate Decision](../reference/activities/runtime/evaluate-decision.md)**: evaluates a decision table on caller facts.
- **Outcomes**: carry the business rejection.
- **Connections**: give the process its own identity toward other systems.
- **Credential headers removed**: the Authorization, Cookie and API-key headers of a request never reach the workflow.

## Checks

- [ ] The workflow declares each caller fact it uses as a typed input with a business name.
- [ ] No input is called token, claims, user or headers.
- [ ] No input, variable or expression holds a token, a claim set or request headers.
- [ ] No script looks for a claim by name.
- [ ] No workflow branches on a role, a scope or a group.
- [ ] No caller fact is mapped from the request body.
- [ ] Every rule that depends on the caller is an If or a decision table labelled as a question.
- [ ] A caller who is not allowed gets a business answer through a declared outcome.
- [ ] No condition contains the name of a calling party.
- [ ] Calls to other systems use the process's connection, not the caller's credentials.
- [ ] A process that a schedule or an event starts has a named party of its own.
