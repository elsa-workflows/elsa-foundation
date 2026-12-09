---
id: migrate-undo-partial-work
title: "Migrating from Elsa 3: partial work"
practice: undo-partial-work
---

# Migrating from Elsa 3: partial work

The Elsa 4 practice is on [Undo partial work](../undo-partial-work.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

Elsa 3 has no compensation. A process that writes to several systems, or several times to one system, is drawn as a row of writes, and each write has its own failure exit:

1. Create the policyholder. On failure: Fault.
2. Create the contract. On failure: Fault.
3. Create each product detail, one call per record. On failure: Fault.
4. Apply the financial consequences. On failure: Fault.

A Fault ends the run where it stands. What was written before stays written. Nothing in the diagram says what was completed, and nothing removes it. The repair is left to a person, guided by the fault message and sometimes by a reference field that the process keeps up to date for that purpose.

Where a set does undo something, it is usually a reservation, released by hand-drawn steps on the paths someone thought of. See [Protect an entity from concurrent change](../protect-an-entity.md).

In one analysed setup of 220 definitions:

- about 4 definitions undid anything, and all of them released a reservation. No definition removed data that an earlier step had written;
- 170 Fault activities in 46 definitions;
- the parties of a request were created in one domain before the policies were written in another. A fault while writing the policies ended the run; by reading, the parties stayed;
- the records of one contract were written one call at a time, with 7 faults in the definition for the contract and 11 in the variants for its product details, and no reversal after any of them;
- a field with a "rollback" reference to the previous contract was kept up to date in the data, as a hint for repair by hand;
- in one definition the messages of two faults were swapped, so the fault after the first write named the second;
- the loop that releases reservations existed in three copies.

## How to recognise it

Search your export for:

- Two or more writes in a row in one definition, each with a failure connection to a Fault.
- Definitions named persist, create, save or update, and how many Faults each has.
- Fault messages that tell the reader to repair, roll back or intervene by hand.
- Fields or variables named rollback, previous or undo.
- Steps that delete or release, and the paths on which they are missing.
- A process that writes in one domain and then calls another domain that can fail.

For each row of writes, write down what remains in each system when write number two, three and four fails. That table is the specification of the compensations.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Row of writes, each with its own Fault | Steps of one compensation scope |
| Nothing after a failed write | The scope undoes the completed steps, newest first |
| Repair by hand from a fault message | The outcome Compensated, with a drawn business path |
| Rollback reference kept in the data | The result of a step, bound to its compensation |
| Hand-drawn release on some paths | A compensation of the step that holds the reservation |
| Many calls for the records of one aggregate | Where the other system allows it, one write activity for the aggregate; otherwise one step per call |
| Failure of an undo | The scope retries, then waits for an operator |

A compensation scope does not reach into a reusable activity it calls. A reusable definition that writes gets its own scope when it is rebuilt.

## What the converter does

- Fault converts to Fault with the same code, message, category and fault type.
- The writes and their failure exits convert as they are. The converter creates no compensation scope and no undo activity.
- ExecuteWorkflow converts to a Dispatch Workflow that waits, with the warning `ELS3-BEHAVIOUR-EXECUTE-WORKFLOW-DURABLE`: the child is now a run of its own.
- A declared outcome that no Complete reaches is dropped from the contract with `ELS3-BEHAVIOUR-OUTCOME-UNREACHED`. This often points to a definition that faults where its caller expects a Fail outcome.
- Converting does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| Per row of writes: what remains when each write fails, and what must happen to it | Process engineer, with a domain expert |
| Per write activity: build the undo, and make both use the operation key | .NET engineer |
| Agree with the owner of each system that it applies a write once per key and can undo it | Architect |
| Group the writes into compensation scopes and order them, hardest to undo last | Process engineer |
| Decide and draw the business path for Compensated | Process engineer, with a domain expert |
| Decide who handles a compensation that keeps failing | Operations |
| Clean up what earlier failed runs left behind, before the first scoped run | Operations and domain expert |

A sound order is: start with the process where a partial write costs most, and build its write activities with their undos before you change its diagram.
