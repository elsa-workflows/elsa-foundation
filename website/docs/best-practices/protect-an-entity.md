---
id: protect-an-entity
title: Protect an entity from concurrent change
principles: [failure-and-rejection-differ, activity-is-a-technical-capability]
capabilities: [compensation-scope, outcomes, start-idempotency-key]
evidence: field
---

# Protect an entity from concurrent change

## Problem

Two requests arrive for the same policy: a change of address and a cancellation. Each reads the policy, works on it for a while and writes it back. If they run at the same time, the second write overwrites the first, or a change is applied to a policy that was cancelled a moment ago.

The usual answer is to reserve the policy while a request works on it. That brings its own problem: a reservation that is taken and never released blocks the policy for everyone, and it is released by hand-drawn steps that are easy to miss on a failure path.

## Practice

**First ask whether a reservation is needed. If it is, the system that owns the entity holds it, it always expires, and the workflow releases it through a compensation scope.**

**Prefer a check on write.** If the owning system can refuse a write that is based on an outdated version of the entity, no reservation is needed. The workflow reads, works, and writes; a refused write is the outcome "Changed in the meantime", and the business decides what follows.

**When the work takes long or touches several systems, reserve.**

```mermaid
flowchart TB
    R[Reserve policy] -->|Reserved| S
    R -->|In use| X[Reject: policy is being changed]
    subgraph S[Compensation scope: change policy]
        direction TB
        A["1. Hold reservation<br/>undo: release policy"]
        B[2. Apply change]
        C[3. Release policy]
        A --> B --> C
    end
    S -->|Done| D[Confirm change]
    S -->|Compensated| E[Report: change not applied]
```

If "Apply change" fails, the scope runs the undo of step 1 and the policy is released. If everything completes, step 3 has released it. No path leaves the scope with the policy still reserved.

Four rules follow:

1. **The reservation lives in the system that owns the entity.** That system is the only one that can enforce it against every caller.
2. **Every reservation expires.** Choose an expiry that fits the longest reasonable duration of the work. A reservation that never expires turns one failed run into a blocked customer.
3. **"In use" is a business answer, not a failure.** The caller is told to try again later, or the request is queued. See [Tell failure from rejection](fail-and-reject.md).
4. **Release is never drawn by hand on individual paths.** The scope owns it.

## In the workflow

1. Check whether the write activity for this entity refuses outdated writes. If it does, use that and stop here.
2. Otherwise add **Reserve** for the entity and connect both outcomes, **Reserved** and **In use**.
3. Put the work in a **Compensation Scope**:
   - make **Hold reservation** the first step, with **Release** as its compensation. This step does nothing except carry the undo, so that the release runs when a later step fails;
   - add the work as the following steps, each with its own compensation where it writes (see [Undo partial work](undo-partial-work.md));
   - make **Release** the last step.
4. Pass the reservation from Reserve to both Release activities by binding to its result.
5. Keep the reserved part short. Do not wait for a person or another party while holding a reservation; finish, release, and reserve again when the work resumes.
6. When the same request may be sent twice, give the start of the workflow an idempotency key, so a repeat does not compete with the original for the same entity.

Cancelling a run does not run compensations. The expiry is what frees the entity then, which is why rule 2 has no exception.

## Provided by the .NET engineer

| What | Why |
|---|---|
| Write activities that refuse an outdated write and report it as an outcome | So most processes need no reservation at all |
| **Reserve** with the outcomes Reserved and In use, and an expiry with a sensible default and an upper limit | So "in use" is a business path and no reservation is unlimited |
| **Release** that succeeds when the reservation is already gone or expired | So releasing twice, or after expiry, is harmless |
| A reservation result that Release takes as input | So the process engineer binds it and does not copy tokens through variables |
| **Hold reservation**: takes the reservation and returns it, and does nothing else | So a compensation scope has a first step that carries Release as its undo |
| Optionally, one scope activity that reserves, runs the activities placed inside it, and releases however they end | So the three parts cannot be drawn apart. Build it once the pattern is used in several processes |

Do not build the reservation on the engine's own infrastructure locks. Those protect the engine's internal work for milliseconds; a business reservation lasts as long as the business work and must be visible to every system that touches the entity.

Signs that something is missing:

- A workflow passes an expiry far in the future because the activity demands one and no default exists.
- Release is drawn in several places in one process.
- A conflict surfaces as a failure with an incident, and someone closes these incidents every day.

## Elsa 4 capabilities used

- **Compensation Scope**, to release on every way out of the work.
- **Outcomes** on the reserve and write activities.
- **Start idempotency key**, to keep a repeated request from competing with itself.

## Signs it is going wrong

- Entities that stay blocked until someone clears them by hand.
- A reservation expiry measured in years.
- Release steps on some failure paths and not on others.
- A reservation held while the process waits for a person.
- "Already in use" reported as a server error.

## Checks

- [ ] A reservation is used only where a check on write is not enough.
- [ ] Every Reserve has both outcomes connected.
- [ ] Every reservation has an expiry that matches the duration of the work.
- [ ] The work between reserve and release is in a compensation scope, with Release as the undo of the first step and as the last step.
- [ ] Release appears nowhere outside that scope.
- [ ] Nothing waits for a person or another party while a reservation is held.
