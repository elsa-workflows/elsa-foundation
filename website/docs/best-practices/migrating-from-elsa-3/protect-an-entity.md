---
id: migrate-protect-an-entity
title: "Migrating from Elsa 3: protecting an entity"
practice: protect-an-entity
---

# Migrating from Elsa 3: protecting an entity

The Elsa 4 practice is on [Protect an entity from concurrent change](../protect-an-entity.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

Elsa 3 gives a process engineer no lock and no scope. A set that must keep two requests off one policy builds both itself:

- **Lock wrapper workflows.** A lock service runs outside the engine. For each of its operations there is a reusable workflow that wraps one HTTP call: try to acquire, release, extend, read. Each looks up the address, fetches a token, calls, and reshapes the answer.
- **Acquire early.** The process acquires the lock near its start, with an expiry that the wrapper demands. The lock token is written into the context object that travels through the process.
- **Release by hand.** A release step is drawn on each exit that someone thought of: after success, when there is no work, when validation fails. A loop over "all locked policies" is copied to each of these places.
- **Conflict as an error.** When the lock is held, the process reads who holds it and reports that through its technical error path.

Every Fault between acquire and release ends the run with the lock still held. With an expiry far in the future, the entity then stays blocked until someone clears the lock by hand.

In one analysed setup of 220 definitions:

- 5 lock wrapper definitions with 7 or 8 inputs for acquire, release and extend. Two of the five had no caller;
- one place acquired a lock, with a literal expiry in the year 9999;
- one release sat on a switch case whose condition required a code to equal two different values at once, so it could never be reached;
- more than 60 Fault activities on the paths after the acquire, counted by reading, none of them preceded by a release;
- three ordinary endings without a release, for example a request that needed work on the policyholder and none on the policy;
- the script that stored the expiry wrote it onto the token text, so it was never stored;
- a failed release was noted in an output that the caller did not read;
- retry on a held lock was a setting on the wrapper's HTTP call, switched by a feature flag;
- a lock conflict was reported to the caller as a technical error.

## How to recognise it

Search your export for:

- Definitions named lock, unlock, acquire, release, reserve or semaphore, and their callers.
- A literal date in the far future near an acquire.
- Every call of the release definition. Then list every way out of the process after the acquire and mark the ones without a release.
- Every Fault that can be reached after the acquire, also inside the definitions it calls.
- Conditions in front of a release. Read each one; a condition that can never be true hides a missing release.
- Scripts that copy a lock token into a context object.
- Feature flags named after locking or retry.

Ask operations how often a lock is cleared by hand. The number tells you how many of the unreleased paths are taken in practice.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Lock wrapper workflows | Activities Reserve and Release, or one scope activity that does both |
| Expiry supplied by the caller, far in the future | An expiry with a default and an upper limit in the activity |
| Release drawn on selected exits | Release as the compensation of the first step of a compensation scope, and as its last step |
| Fault with the lock still held | The scope releases when a step faults |
| Conflict through the error path | The outcome "In use", with a business path |
| Retry by feature flag on the HTTP call | A decision in the activity, or a drawn path that asks the caller to try again |
| Lock token in a context object | The result of Reserve, bound to Release |
| A lock for every change | A check on write where the owning system supports it; a reservation only where it does not |

## What the converter does

- The lock wrapper definitions convert as reusable activities, like any reusable definition. They stay wrappers around an HTTP call.
- The acquire, the release steps and the conditions in front of them convert as they are. The converter does not evaluate a condition, does not judge an expiry and does not find a path without a release.
- A connection Elsa 3 could never follow, such as one that leaves a Complete, is removed with `ELS3-BEHAVIOUR-DEAD-CONNECTION-REMOVED`. A release behind an impossible condition is not such a connection and stays.
- Fault converts to Fault. A converted Fault still ends the run with the reservation held.
- A computed Authorization on the wrapper's HTTP call converts with the advice to use a connection (`ELS3-BEHAVIOUR-HTTP-AUTHORIZATION-CONNECTION`); a script that reads configuration is refused unless the host registers the function (`ELS3-JS-HOST-FUNCTION-MISSING`).
- Converting does not apply the practice. A converted process has the same unreleased paths as before.

## Plan items

| Item | Owner |
|---|---|
| List every path after the acquire and whether it releases, Faults in called definitions included | Process engineer |
| Decide per entity: check on write, or reservation | Architect, with the owner of the system |
| Give the lock service a maximum expiry, and clear the locks that are held today | .NET engineer and operations |
| Build Reserve and Release with outcomes, a default expiry and a harmless second release | .NET engineer |
| Put the reserved work in a compensation scope; remove every hand-drawn release | Process engineer |
| Turn the conflict into the outcome "In use" and agree the answer to the caller | Process engineer, with a domain expert |
| Remove the lock token from the context object and the locking feature flags | Process engineer |

A sound order is: limit the expiry in the lock service first, because that helps the running setup at once. Then build the activities, and change the process last.
