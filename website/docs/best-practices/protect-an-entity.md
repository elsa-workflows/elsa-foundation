# Protect an entity from concurrent change

## Problem

Two changes arrive for the same policy: a change of address and a cancellation. Each change reads the policy, works on it for a while and writes it back. If the two run at the same time, the second write overwrites the first. Or one run changes a policy that another run cancelled a moment ago.

The usual answer is a reservation on the policy while the work on it continues. That answer brings its own problem. If a run takes a reservation and never releases it, the reservation blocks the policy for everyone. And steps drawn by hand release it. These steps are easy to miss on a failure path.

## What Elsa 4 does for you

- If a start through the runtime API or a standalone HTTP trigger carries an idempotency key, the host starts the run once for that published version. A repeated request then does not compete with the original for the same entity. This holds while the host still keeps the key, one hour by default for the runtime API. A later repeat starts a new run. See [Survive a repeated request](repeat-safely.md).
- Two runs of the same workflow are separate. Nothing in the host stops two runs that change the same entity, such as a policy, in another system.

The host holds no business reservation. Its own locks protect its internal work for milliseconds. Other systems cannot see these locks. The locks do not last as long as the business work.

## Practice

**First ask if you need a reservation. If you need one, the system that owns the entity holds it. The reservation always expires. The workflow releases it through a compensation scope.**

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
| The owning system can refuse a write that uses an old version of the entity | A check on write: read, work, write. A refused write is the outcome "Changed in the meantime" |
| The work takes long, or touches several systems | Reserve and release: a reservation in the owning system. A compensation scope releases it |

If "Apply change" fails, the scope runs the undo of step 1. The undo releases the policy. If all steps complete, step 3 releases the policy. No path leaves the scope with the policy still reserved.

## Why

- **A check on write needs no reservation.** Nothing can stay blocked. The business decides what follows a conflict.
- **Only the owning system can enforce a reservation against every caller.** If another place holds a reservation, callers that do not know about it ignore it.
- **A reservation that never expires turns one failed run into a blocked customer.**
- **If you draw a release by hand, some path misses it.** The compensation scope releases on every way out of the work.
- **If you cancel a run, the host does not run its compensations.** Then only the expiry frees the entity.

## Rules

1. **Prefer a check on write.** Reserve only in two cases: the owning system cannot refuse an outdated write, or the work takes long or touches several systems.
2. **The reservation lives in the system that owns the entity.** Only that system can enforce it against every caller.
3. **Every reservation expires.** Choose an expiry for the longest reasonable duration of the work. This rule has no exception.
4. **"In use" is a business answer, not a failure.** The workflow tells the caller to retry later, or puts the request in a queue. See [Tell failure from rejection](fail-and-reject.md).
5. **Never draw the release by hand on single paths.** The scope owns the release. See [Undo partial work](undo-partial-work.md).
6. **Do not hold a reservation while the run waits.** Finish and release. Reserve again when the work continues.

## In the workflow

1. See if the write activity for this entity refuses outdated writes. If it does, use that activity. Connect its outcome "Changed in the meantime". Then stop here.
2. If it does not, add **Reserve** for the entity. Connect both outcomes, **Reserved** and **In use**.
3. Put the work in a **Compensation Scope**:
   - Make **Hold reservation** the first step, with **Release** as its compensation. This step does nothing except carry the undo. If a later step fails, the release then runs.
   - Add the work as the next steps. Give each step that writes its own compensation (see [Undo partial work](undo-partial-work.md)).
   - Make **Release** the last step.
4. Bind both Release steps to the result of Reserve. This gives them the reservation.
5. Keep the reserved part short. Do not wait for a person or another party while you hold a reservation.
6. If the same request can arrive twice, give the start of the workflow an idempotency key. See [Survive a repeated request](repeat-safely.md).

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| Write activities that refuse an outdated write and report it as an outcome | Activity | A workflow reserves an entity only to prevent the overwrite of a change |
| **Reserve** with the outcomes Reserved and In use | Activity | A conflict shows as a failure with an incident. Someone closes these incidents every day |
| An expiry on Reserve with a sensible default and an upper limit | Activity | A workflow gives an expiry far in the future. The activity demands an expiry and has no default |
| **Release** that succeeds when the reservation is already gone or expired | Undo activity | A second release, or a release after the expiry, faults |
| A reservation result that Release takes as input | Activity | The workflow copies a token through variables to get it to Release |
| **Hold reservation**: takes the reservation, returns it, and does nothing else | Activity | A compensation scope has no first step to carry Release as its undo |
| One scope activity that reserves, runs the steps inside it, and releases at each end of these steps | Activity | Several workflows use the reserve-and-release pattern. Or one workflow has Release in several places |
| The owning system holds the reservation, with a maximum expiry | Agreement | Entities stay blocked until someone clears them by hand |

When you ask for Reserve and Release, give the entity and the longest reasonable duration of the work. Also say what answer the caller gets when the entity is in use. Do not ask for a reservation on the host's own locks.

## Elsa 4 capabilities used

- **[Compensation Scope](../reference/activities/compensation/compensation-scope.md)**: releases on every way out of the work. *Not yet run by the default host.*
- **Outcomes**: on the reserve and write activities.
- **Start idempotency key**: makes sure that a repeated request does not compete with the original, while the host keeps the key.
- **Installed activities with child activities**: a scope activity built in code. It derives from Composite Activity and runs the steps that you put inside it.
- **A scope activity that calls a system**: a scope activity with child activities and a connection or credential input, such as one that reserves and releases. *Not yet run by the default host.*

## Checks

- [ ] Every Reserve is for an entity whose owning system cannot refuse an outdated write, or for work that is long or touches several systems.
- [ ] Every Reserve has both outcomes connected.
- [ ] Every reservation has an expiry.
- [ ] No reservation has an expiry longer than the upper limit of its activity.
- [ ] The work between reserve and release is in a compensation scope.
- [ ] The first step of that scope has Release as its undo.
- [ ] The last step of that scope is Release.
- [ ] Release is nowhere outside that scope.
- [ ] No step waits for a person or another party while the run holds a reservation.
- [ ] The workflow never reports an "In use" answer to the caller as a server error.
