# Migrating from Elsa 3: partial work

The Elsa 4 practice is on [Undo partial work](../undo-partial-work.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

Elsa 3 has no compensation. A workflow can write to several systems, or several times to one system. The engineer then draws a row of writes, and each write has its own failure exit:

1. Create the policyholder. On failure: Fault.
2. Create the contract. On failure: Fault.
3. Create each product detail, one call for each record. On failure: Fault.
4. Apply the financial consequences. On failure: Fault.

A Fault ends the run at its current position. The data that the earlier steps wrote stays. Nothing in the diagram says what the run completed, and nothing removes it. A person must do the repair. The fault message guides that person. Sometimes a reference field also guides that person: the workflow keeps that field up to date for this purpose.

Some sets of workflows undo something. Usually that is a reservation, released by steps drawn by hand on the paths that somebody thought of. See [Protect an entity from concurrent change](../protect-an-entity.md).

In one analysed setup of 220 definitions:

- about 4 definitions undid anything, and all of them released a reservation. No definition removed data that an earlier step wrote;
- 170 Fault activities in 46 definitions;
- the workflow created the parties of a request in one domain before it wrote the policies in another domain. A fault during the write of the policies ended the run. By reading, the parties stayed;
- the workflow wrote the records of one contract one call at a time. The definition for the contract had 7 faults, and the variants for its product details had 11. No reversal came after any of them;
- the data kept a field with a "rollback" reference to the previous contract up to date, as a hint for repair by hand;
- in one definition, the messages of two faults were swapped. So the fault after the first write named the second write;
- the loop that releases reservations existed in three copies.

## How to recognise it

Search your export for:

- Two or more writes in a row in one definition, each with a failure connection to a Fault.
- Definitions with the name persist, create, save or update, and how many Faults each has.
- Fault messages that tell the reader to repair, roll back or intervene by hand.
- Fields or variables with the name rollback, previous or undo.
- Steps that delete or release, and the paths that do not have them.
- A workflow that writes in one domain and then calls another domain that can fail.

For each row of writes, write down what remains in each system when write two, three or four fails. That table is the specification of the compensations.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Row of writes, each with its own Fault | Steps of one compensation scope |
| Nothing after a failed write | The scope undoes the completed steps, newest first |
| Repair by hand from a fault message | The outcome Compensated, with a drawn business path |
| Rollback reference kept in the data | The result of a step, bound to its compensation |
| Release drawn by hand on some paths | A compensation of the step that holds the reservation |
| Many calls for the records of one aggregate | Where the other system allows it, one write activity for the aggregate; if not, one step for each call |
| Failure of an undo | The scope retries, then waits for an operator |

A compensation scope does not go into a reusable activity that it calls. When the platform team or the workflow engineer rebuilds a reusable definition that writes, that definition gets its own scope.

## What the converter does

- Fault converts to Fault with the same code, message, category and fault type.
- The writes and their failure exits convert without change. The converter makes no compensation scope and no undo activity.
- ExecuteWorkflow converts to a Dispatch Workflow that waits, with the warning `ELS3-BEHAVIOUR-EXECUTE-WORKFLOW-DURABLE`. The child is now a run of its own.
- The converter removes a declared outcome that no Complete reaches from the contract, with `ELS3-BEHAVIOUR-OUTCOME-UNREACHED`. This often shows a definition that faults where its caller expects a Fail outcome.
- The conversion does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| For each row of writes: what remains when each write fails, and what must happen to it | Workflow engineer, with a domain expert |
| For each write activity: make the undo, and make both use the operation key | Platform team |
| Agree with the owner of each system that the system applies a write once for each key and can undo it | Architect |
| Put the writes into compensation scopes, and order them with the hardest to undo last | Workflow engineer |
| Decide and draw the business path for Compensated | Workflow engineer, with a domain expert |
| Decide who acts on a compensation that continues to fail | Operator |
| Before the first run with a scope, remove what earlier failed runs left | Operator and domain expert |

A sound order is:

1. Start with the workflow where a partial write costs most.
2. Make its write activities with their undos.
3. Change its diagram.
