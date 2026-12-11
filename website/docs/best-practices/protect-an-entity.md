# Protect an entity from concurrent change

## Problem

Two requests arrive for the same policy: a change of address and a cancellation. Each reads the policy, works on it for a while and writes it back. If they run at the same time, the second write overwrites the first. Or a change is applied to a policy that was cancelled a moment ago.

The usual answer is to reserve the policy while a request works on it. That brings its own problem. A reservation that is taken and never released blocks the policy for everyone. And it is released by hand-drawn steps that are easy to miss on a failure path.

## What you get without doing anything

- A start that carries an idempotency key is started once, so a repeated request does not compete with the original for the same entity.
- Two runs of the same workflow are separate. Nothing in the engine stops two runs from changing the same entity, such as a policy, in another system.

The engine holds no business reservation. Its own locks protect its internal work for milliseconds. They are not visible to other systems and do not last as long as the business work.

## Practice

**First ask whether a reservation is needed. If it is, the system that owns the entity holds it, it always expires, and the workflow releases it through a compensation scope.**

For example, in an insurance company:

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

| The situation | Use |
|---|---|
| The owning system can refuse a write based on an outdated version of the entity | A check on write: read, work, write. A refused write is the outcome "Changed in the meantime" |
| The work takes long, or touches several systems | Reserve and release: a reservation in the owning system, released through a compensation scope |

If "Apply change" fails, the scope runs the undo of step 1 and the policy is released. If everything completes, step 3 has released it. No path leaves the scope with the policy still reserved.

## Why

- **A check on write needs no reservation.** Nothing can stay blocked, and the business decides what follows a conflict.
- **Only the owning system can enforce a reservation against every caller.** A reservation held anywhere else is ignored by callers that do not know about it.
- **A reservation that never expires turns one failed run into a blocked customer.**
- **A release drawn by hand is missed on some path.** The compensation scope releases on every way out of the work.
- **Cancelling a run does not run compensations.** Then only the expiry frees the entity.

## Rules

1. **Prefer a check on write.** Reserve only when the owning system cannot refuse an outdated write, or when the work takes long or touches several systems.
2. **The reservation lives in the system that owns the entity.** That system is the only one that can enforce it against every caller.
3. **Every reservation expires.** Choose an expiry that fits the longest reasonable duration of the work. This rule has no exception.
4. **"In use" is a business answer, not a failure.** The caller is told to try again later, or the request is queued. See [Tell failure from rejection](fail-and-reject.md).
5. **Release is never drawn by hand on individual paths.** The scope owns it. See [Undo partial work](undo-partial-work.md).
6. **Do not hold a reservation while the process waits.** Finish, release, and reserve again when the work resumes.

## In the workflow

1. Check whether the write activity for this entity refuses outdated writes. If it does, use that, connect its outcome "Changed in the meantime", and stop here.
2. Otherwise add **Reserve** for the entity and connect both outcomes, **Reserved** and **In use**.
3. Put the work in a **Compensation Scope**:
   - make **Hold reservation** the first step, with **Release** as its compensation. This step does nothing except carry the undo. The release then runs when a later step fails;
   - add the work as the following steps, each with its own compensation where it writes (see [Undo partial work](undo-partial-work.md));
   - make **Release** the last step.
4. Pass the reservation from Reserve to both Release activities by binding to its result.
5. Keep the reserved part short. Do not wait for a person or another party while holding a reservation.
6. When the same request may be sent twice, give the start of the workflow an idempotency key. See [Survive a repeated request](repeat-safely.md).

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Write activities that refuse an outdated write and report it as an outcome | Activity | A process reserves an entity only to avoid overwriting a change |
| **Reserve** with the outcomes Reserved and In use | Activity | A conflict surfaces as a failure with an incident, and someone closes these incidents every day |
| An expiry on Reserve with a sensible default and an upper limit | Activity | A workflow passes an expiry far in the future because the activity demands one and no default exists |
| **Release** that succeeds when the reservation is already gone or expired | Undo activity | Releasing twice, or after expiry, faults |
| A reservation result that Release takes as input | Activity | A token is copied through variables to reach Release |
| **Hold reservation**: takes the reservation, returns it, and does nothing else | Activity | A compensation scope has no first step to carry Release as its undo |
| One scope activity that reserves, runs the activities placed inside it, and releases however they end | Activity | The reserve-and-release pattern is used in several processes, or Release is drawn in several places in one process |
| The owning system holds the reservation, with a maximum expiry | Agreement | Entities stay blocked until someone clears them by hand |

When you ask for Reserve and Release, give the entity, the longest reasonable duration of the work, and what the caller is told when the entity is in use. Do not ask for a reservation on the engine's own locks.

## Elsa 4 capabilities used

- **[Compensation Scope](../reference/activities/compensation/compensation-scope.md)**: releases on every way out of the work. *Not yet run by the default host.*
- **Outcomes**: on the reserve and write activities.
- **Start idempotency key**: keeps a repeated request from competing with itself.
- **Installed activities with child activities**: a scope activity built in code that runs the steps placed inside it. *Not yet run by the default host.*

## Checks

- [ ] Every Reserve is for an entity whose owning system cannot refuse an outdated write, or for work that is long or touches several systems.
- [ ] Every Reserve has both outcomes connected.
- [ ] Every reservation has an expiry.
- [ ] No reservation has an expiry longer than the upper limit of its activity.
- [ ] The work between reserve and release is in a compensation scope.
- [ ] The first step of that scope has Release as its undo.
- [ ] The last step of that scope is Release.
- [ ] Release appears nowhere outside that scope.
- [ ] Nothing waits for a person or another party while a reservation is held.
- [ ] No "In use" answer is reported to the caller as a server error.
