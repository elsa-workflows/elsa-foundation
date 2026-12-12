# Migrating from Elsa 3: protecting an entity

The Elsa 4 practice is on [Protect an entity from concurrent change](../protect-an-entity.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

Elsa 3 gives a workflow engineer no lock and no scope. A set of workflows that must keep two requests away from one policy makes both itself:

- **Lock wrapper workflows.** A lock service runs outside the engine. For each operation of that service, a reusable workflow contains one HTTP call: try to acquire, release, extend, read. Each of these workflows reads the address, gets a token, calls the service, and changes the shape of the answer.
- **Acquire early.** The workflow acquires the lock near its start, with an expiry that the wrapper demands. A step writes the lock token into the context object that moves through the workflow.
- **Release by hand.** The engineer draws a release step on each exit that somebody thought of: after success, when there is no work, when validation fails. The engineer also copies a loop over "all locked policies" to each of these places.
- **Conflict as an error.** When somebody else holds the lock, the workflow reads who holds it. Then it reports that through its technical error path.

Each Fault between acquire and release ends the run, and the lock stays held. If the expiry is far in the future, the entity then stays blocked. It stays blocked until somebody clears the lock by hand.

In one analysed setup of 220 definitions:

- 5 lock wrapper definitions with 7 or 8 inputs for acquire, release and extend. Two of the five had no caller;
- one place acquired a lock, with a literal expiry in the year 9999;
- one release was on a switch case that the workflow could never reach. Its condition needed a code to be equal to two different values at the same time;
- more than 60 Fault activities on the paths after the acquire, counted by reading. No release came before any of them;
- three ordinary endings without a release. For example, a request that needed work on the policyholder and no work on the policy;
- the script that stored the expiry wrote it onto the token text. So the workflow never stored the expiry;
- a failed release went into an output that the caller did not read;
- a retry on a held lock was a setting on the HTTP call of the wrapper. A feature flag switched it;
- the workflow reported a lock conflict to the caller as a technical error.

## How to recognise it

Search your export for:

- Definitions with the name lock, unlock, acquire, release, reserve or semaphore, and their callers.
- A literal date in the far future near an acquire.
- Each call of the release definition. Then list each way out of the workflow after the acquire. Mark the ways out without a release.
- Each Fault that the run can reach after the acquire, also in the definitions that the workflow calls.
- Conditions in front of a release. Read each condition. A condition that can never be true hides a missing release.
- Scripts that copy a lock token into a context object.
- Feature flags with a name about locking or retry.

Ask the operator how often somebody clears a lock by hand. The number tells you how many of the paths without a release happen in practice.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Lock wrapper workflows | Activities Reserve and Release, or one scope activity that does both |
| Expiry from the caller, far in the future | An expiry with a default and an upper limit in the activity |
| Release drawn on selected exits | Release as the compensation of the first step of a compensation scope, and as its last step |
| Fault with the lock still held | The scope releases when a step faults |
| Conflict through the error path | The outcome "In use", with a business path |
| Retry by feature flag on the HTTP call | A decision in the activity, or a drawn path that asks the caller to try again |
| Lock token in a context object | The result of Reserve, bound to Release |
| A lock for each change | A check on write where the owning system supports it; a reservation only where it does not |

## What the converter does

- The lock wrapper definitions convert as reusable activities, like all reusable definitions. They stay wrappers around an HTTP call.
- The acquire, the release steps and the conditions in front of them convert without change. The converter does not evaluate a condition, does not judge an expiry and does not find a path without a release.
- Elsa 3 could never follow some connections, such as a connection that leaves a Complete. The converter removes such a connection with `ELS3-BEHAVIOUR-DEAD-CONNECTION-REMOVED`. A release behind an impossible condition is not such a connection, and it stays.
- Fault converts to Fault. A converted Fault still ends the run, and the reservation stays held.
- A computed Authorization on the HTTP call of the wrapper converts with the advice to use a connection (`ELS3-BEHAVIOUR-HTTP-AUTHORIZATION-CONNECTION`).
- The converter refuses a script that reads configuration, if the host does not register the function (`ELS3-JS-HOST-FUNCTION-MISSING`).
- The conversion does not apply the practice. A converted workflow has the same paths without a release as before.

## Plan items

| Item | Owner |
|---|---|
| List each path after the acquire and if it releases, with the Faults in called definitions | Workflow engineer |
| Decide for each entity: check on write, or reservation | Architect, with the owner of the system |
| Give the lock service a maximum expiry, and clear the locks that the service holds today | Platform team and the operator |
| Make Reserve and Release with outcomes, a default expiry and a harmless second release | Platform team |
| Put the reserved work in a compensation scope; remove each release that somebody drew by hand | Workflow engineer |
| Change the conflict into the outcome "In use", and agree the answer to the caller | Workflow engineer, with a domain expert |
| Remove the lock token from the context object, and remove the locking feature flags | Workflow engineer |

A sound order is:

1. Limit the expiry in the lock service. That helps the current setup at once.
2. Make the activities.
3. Change the workflows.
