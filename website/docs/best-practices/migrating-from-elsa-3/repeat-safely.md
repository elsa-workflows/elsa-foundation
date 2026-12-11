# Migrating from Elsa 3: repeated requests

The Elsa 4 practice is on [Survive a repeated request](../repeat-safely.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

An Elsa 3 HTTP endpoint starts a run for every request it receives. Nothing on the endpoint recognises a repeat. A set therefore protects itself in other ways, or not at all:

- The entry workflow makes a new unique id, joins it to the caller's correlation header, and uses the result as the correlation id. The part in front of the separator is returned as the reference of the request. Two arrivals of one request get two different references.
- A reservation on the entity rejects a second request for the same entity while the first runs. This covers changes to an existing entity and does not cover the creation of a new one.
- A job trigger gets the singleton activation strategy, so a second start is not admitted while one runs.
- An import checks "has this file been imported?" and raises a fault when it has.
- Generated request ids are written to the records of the other system, where they could be used to recognise a repeat.

In one analysed setup of 220 definitions:

- about 4 definitions dealt with repeats in any way;
- 132 definitions set a correlation id, and the expression that cuts the reference from the correlation id occurred 195 times;
- by reading, a repeated request for a new policy gets a new reference and runs again. Nothing in the definitions stops it;
- request ids were written to the other system's records. No check of them before a write was found;
- the import of a file that had been imported before ended in a fault inside the loop, which stopped the remaining files;
- the singleton activation strategy was set on 10 definitions.

## How to recognise it

Search your export for:

- Entry workflows that generate a GUID and put it in the correlation id.
- Scripts that split the correlation id to get a reference.
- Endpoints that create something and have no check on an identifier supplied by the caller.
- `activationStrategyType` set to a singleton or correlation strategy.
- Steps named "already imported", "exists" or "duplicate", and whether they end in a Fault.
- Request or transaction ids that are sent along with a write.

Then ask the owners of the calling systems one question: what do you do when you get no answer? If the answer is "send it again", every creating endpoint needs this page.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| New unique id per arrival as the identity of a request | A request key supplied by the caller, sent as the start idempotency key |
| Reference cut from the correlation id by a script | The business key, set once with Set Correlation Id; a run it starts takes it over unless that run has a business key of its own |
| No check on a repeated creation | A registration step with the outcome Already registered |
| Reservation used to reject a second request | A reservation where it is needed, and a start key so a repeat does not compete with the original |
| Singleton activation strategy | A start key, and an "Open job run" step with the outcome Already running |
| "Imported before" as a fault | An outcome, counted in the summary |
| Request id written along with a write | The operation key, which the other system checks |

## What the converter does

- The Elsa 3 activity that sets the correlation id converts to Set Correlation Id. A script call `getCorrelationId()` converts to a read of the run's correlation id.
- A singleton, correlated singleton, correlation or custom activation strategy is refused (`ELS3-ACTIVITY-WORKFLOW-OPTION-UNSUPPORTED`). Elsa 4 starts a run for every start request; change the definition in Elsa 3 and export again.
- Dispatch Workflow with an empty correlation id gives the child the parent's correlation id. A converted bulk dispatch without a correlation function does the same; the warning `ELS3-BEHAVIOUR-BULK-DISPATCH-ITEM-INPUTS` names this difference.
- The converter adds no idempotency key and no business check. Callers must start sending a key.
- Converting does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| List every entry that creates or changes something, with what its callers do on a missing answer | Workflow engineer, with the owners of the calling systems |
| Agree a request key with each caller and how it is sent | Architect |
| Replace the generated id by the business key as correlation id | Workflow engineer |
| Build the registration activities and the "imported before" checks | Platform team |
| Make write activities pass the operation key and say "safe to repeat" in their description, and agree with each system owner that the key is honoured | Platform team |
| Turn "already exists" faults into outcomes with a drawn path | Workflow engineer |
| Remove the singleton strategy before the export | Workflow engineer |

A sound order is: start with the entries that create money or contracts, because a repeat costs most there.
