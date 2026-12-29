# Migrating from Elsa 3: repeated requests

The Elsa 4 practice is on [Survive a repeated request](../repeat-safely.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

An Elsa 3 HTTP endpoint starts a run for each request that it receives. Nothing on the endpoint recognises a repeat. So a set of workflows protects itself in other ways, or not at all:

- The entry workflow makes a new unique id and joins it to the correlation header of the caller. It uses the result as the correlation id. The workflow returns the part in front of the separator as the reference of the request. So two arrivals of one request get two different references.
- A reservation on the entity rejects a second request for the same entity while the first request runs. This covers changes to an existing entity. It does not cover the creation of a new entity.
- A job trigger gets the singleton activation strategy. So the engine does not admit a second start while one run is active.
- An import checks "did we import this file before?". If yes, it raises a fault.
- The workflows write generated request ids to the records of the other system. The other system could use them to recognise a repeat.

In one analysed setup of 220 definitions:

- about 4 definitions acted on repeats in any way;
- 132 definitions set a correlation id. The expression that cuts the reference from the correlation id appeared 195 times;
- by reading, a repeated request for a new policy gets a new reference and runs again. Nothing in the definitions stops it;
- the workflows wrote request ids to the records of the other system. We found no check of them before a write;
- the import of a file that the job had imported before ended in a fault in the loop. That fault stopped the remaining files;
- 10 definitions had the singleton activation strategy.

## How to recognise it

Search your export for:

- Entry workflows that make a GUID and put it in the correlation id.
- Scripts that split the correlation id to get a reference.
- Endpoints that make something and have no check on an identifier from the caller.
- `activationStrategyType` set to a singleton or correlation strategy.
- Steps with the name "already imported", "exists" or "duplicate", and if they end in a Fault.
- Request or transaction ids that a step sends together with a write.

Then ask the owners of the calling systems one question: what do you do when you get no answer? If the answer is "send it again", each endpoint that makes something needs this page.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| New unique id for each arrival as the identity of a request | A request key from the caller, sent as the start idempotency key |
| Reference that a script cuts from the correlation id | The business key, set once with Set Correlation Id. A run that it starts takes the key, if that run has no business key of its own |
| No check on a repeated creation | A registration step with the outcome Already registered |
| Reservation that rejects a second request | A reservation where it is necessary, and a start key, so a repeat does not compete with the original |
| Singleton activation strategy | The Singleton [activation strategy](../../essentials/activation-strategies.md) refuses a second start while a run is active. It does not recognise a repeat after the run ends. For that, a start key, and an "Open job run" step with the outcome Already running |
| "Imported before" as a fault | An outcome, counted in the summary |
| Request id sent together with a write | The operation key, which the other system checks |

## What the converter does

- The Elsa 3 activity that sets the correlation id converts to Set Correlation Id. A script call `getCorrelationId()` converts to a read of the correlation id of the run.
- The converter keeps the built-in activation strategies: singleton, correlated singleton and correlation. It gives a warning (`ELS3-BEHAVIOUR-ACTIVATION-STRATEGY-LIMITS-DIFFER`), because Elsa 4 also applies the strategy to dispatched runs. It refuses a custom activation strategy (`ELS3-ACTIVITY-WORKFLOW-OPTION-UNSUPPORTED`).
- If Dispatch Workflow has an empty correlation id, it gives the child the correlation id of the parent. A converted bulk dispatch without a correlation function does the same. The warning `ELS3-BEHAVIOUR-BULK-DISPATCH-ITEM-INPUTS` names this difference.
- The converter adds no idempotency key and no business check. Callers must start to send a key.
- The conversion does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| List each entry that makes or changes something, with what its callers do when no answer comes | Workflow engineer, with the owners of the calling systems |
| Agree a request key with each caller, and how the caller sends it | Architect |
| Replace the generated id with the business key as correlation id | Workflow engineer |
| Make the registration activities and the "imported before" checks | Platform team |
| Make write activities send the operation key, and say "safe to repeat" in their description. Agree with each system owner that the system checks the key | Platform team |
| Change "already exists" faults into outcomes with a drawn path | Workflow engineer |
| Check each singleton strategy: does it prevent an overlap, or must it recognise a repeat? For a repeat, add a start key | Workflow engineer |

A sound order is: start with the entries that create money or contracts. A repeat costs most there.
