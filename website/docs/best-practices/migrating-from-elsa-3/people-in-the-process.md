# Migrating from Elsa 3: people in the process

The Elsa 4 practice is on [Hand a case to a person and continue](../people-in-the-process.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

Elsa 3 has a RunTask activity and events, but no inbox, no forms and no assignment. So when a set of workflows needs a person in the business process, it often solves that outside the engine:

1. The workflow reaches a case that a person must assess. It calls a ticket service, stores the original request, tells the caller, and ends.
2. Staff work in another application. They overrule the case there, and that makes an approval record. A four-eyes rule decides if a second person is necessary.
3. The front end reads the stored request back. It submits the request again as a new request, with a reference to the approval.
4. The new run starts from the beginning and finds the reference. It verifies the approval and marks it as used. Then it continues past the point where the first run stopped.

Nothing in the set of workflows waits. An id that moves through another application connects the two halves.

In one analysed setup of 220 definitions:

- no definition contained an event, a signal, a run-task or another human-task activity;
- about 12 definitions served the loop around it. They made a ticket, listed tickets for staff, made an approval, verified it, applied four eyes, marked it used, and prepared the re-submit;
- the re-submit was a new transaction with a reference to the transaction before it. A step read the original request back from a store to make it;
- the four-eyes rule was a script of 2,171 characters. The condition in front of it had an early `return true`. So the feature flag that must switch the check had no effect;
- some flows did not allow the hand-over to a person. In such a flow, a rejected case or a case to assess matched no branch. The workflow reported it as a server error, with the text of an unknown status.

## How to recognise it

Search your export for:

- Calls to a ticket, case or exception service, followed by the end of the workflow.
- Definitions whose name contains ticket, bypass, overrule, approval, re-submit or resubmit.
- An input or field that refers to an earlier request or to a ticket id. Also a decision near the start that asks if that input is present.
- A step that stores the incoming request "for later".
- Scripts that compare user ids, or that have a name about a four-eyes check.
- Endpoints that only list or get tickets for a front end.
- RunTask activities, and Event activities that wait for the answer of a person.

Before you plan, draw the whole loop once, across the applications. The business process is longer than any single definition.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Create a ticket and end | Create User Task; the run waits |
| Staff decide in another application | The task inbox, or the same tasks in the business application through the API |
| Approval record that a step verifies and marks as used | The selected action is the outcome of the task; nothing to verify after it |
| Re-submit as a new request | Gone; the same run continues |
| Stored original request | Gone; the run still has its data |
| Four-eyes script | Two tasks, and a four-eyes rule from the platform team |
| Endpoints that list tickets | The inbox and the task API |
| Feature flag in front of the check | A decision in the diagram, or a decision table |

Open tickets and approvals of the old setup are data, not definitions. For each of them, decide: finish it in the old setup, or load it as a task.

## What the converter does

- RunTask has no counterpart, and the converter refuses it (`ELS3-ACTIVITY-NO-COUNTERPART`).
- Event and PublishEvent convert.
- The calls to a ticket service, the verification steps and the re-submit endpoints convert as HTTP calls, scripts and endpoints. The converter does not change them into user tasks.
- The converter refuses a script that reads a feature flag from configuration, if the host does not register the function (`ELS3-JS-HOST-FUNCTION-MISSING`).
- The conversion does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| Draw the full loop from "needs a person" to "business process continues", across applications | Workflow engineer, with a domain expert |
| List the tasks: who decides, on which facts, with which actions | Workflow engineer, with a domain expert |
| Enable user tasks, define the groups, and make or connect the forms | Platform team |
| Decide where staff work: the inbox, or tasks in the business application | Architect |
| Supply the four-eyes rule | Platform team |
| Replace the ticket creation with a task, and connect its actions; remove the re-submit path | Workflow engineer |
| Give each task a deadline path | Workflow engineer, with a domain expert |
| Decide what happens to tickets and approvals that are open at the time of migration | Domain expert and the operator |
| Remove the ticket endpoints when no front end calls them | Workflow engineer |

A sound order is:

1. Select one kind of exception.
2. Move it completely, with the staff screen.
3. Run it next to the old loop.
4. Move the other kinds.
