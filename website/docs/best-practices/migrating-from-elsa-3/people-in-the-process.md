---
id: migrate-people-in-the-process
title: "Migrating from Elsa 3: people in the process"
practice: people-in-the-process
---

# Migrating from Elsa 3: people in the process

The Elsa 4 practice is on [Hand a case to a person and continue](../people-in-the-process.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

Elsa 3 has a RunTask activity and events, and no inbox, forms or assignment. A set that needs a person in the process therefore often solves it outside the engine:

1. The process reaches a case that a person must assess. It calls a ticket service, stores the original request, tells the caller, and ends.
2. Staff work in another application. They overrule the case there, which creates an approval record. A four-eyes rule decides whether a second person is needed.
3. The front end reads the stored request back and submits it again as a new request, with a reference to the approval.
4. The new run starts from the beginning, finds the reference, verifies the approval, marks it as used, and carries on past the point where the first run stopped.

Nothing in the workflow set waits. The link between the two halves is an id that travels through another application.

In one analysed setup of 220 definitions:

- no definition contained an event, a signal, a run-task or another human-task activity;
- about 12 definitions served the loop around it: create a ticket, list tickets for staff, create an approval, verify it, apply four eyes, mark it used, prepare the re-submit;
- the re-submit was a new transaction with a reference to its predecessor, and the original request was read back from a store to build it;
- the four-eyes rule was a script of 2,171 characters. An early `return true` in the condition in front of it made the feature flag that should switch the check without effect;
- a case that was rejected or had to be assessed, in a flow where the hand-over to a person was not allowed, matched no branch and was reported as a server error with the text of an unknown status.

## How to recognise it

Search your export for:

- Calls to a ticket, case or exception service followed by the end of the workflow.
- Definitions whose name contains ticket, bypass, overrule, approval, re-submit or resubmit.
- An input or field that refers to an earlier request or to a ticket id, and a decision near the start that asks whether it is present.
- A step that stores the incoming request "for later".
- Scripts that compare user ids, or that are named after a four-eyes check.
- Endpoints that only list or fetch tickets for a front end.
- RunTask activities, and Event activities that wait for a person's answer.

Draw the whole loop once, across the applications, before you plan. The process the business sees is longer than any single definition.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Create a ticket and end | Create User Task; the run waits |
| Staff decide in another application | The task inbox, or the same tasks in the business application through the API |
| Approval record that is verified and marked as used | The chosen action is the outcome of the task; nothing to verify afterwards |
| Re-submit as a new request | Gone; the same run continues |
| Stored original request | Gone; the run still has its data |
| Four-eyes script | Two tasks and a rule provided by the .NET engineer |
| Endpoints that list tickets | The inbox and the task API |
| Feature flag in front of the check | A decision in the diagram or a decision table |

Open tickets and approvals of the old setup are data, not definitions. Decide whether they are finished in the old setup or loaded as tasks.

## What the converter does

- RunTask has no counterpart and is refused (`ELS3-ACTIVITY-NO-COUNTERPART`).
- Event and PublishEvent convert.
- The calls to a ticket service, the verification steps and the re-submit endpoints convert as the HTTP calls, scripts and endpoints they are. The converter does not turn them into user tasks.
- A script that reads a feature flag from configuration is refused unless the host registers the function (`ELS3-JS-HOST-FUNCTION-MISSING`).
- Converting does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| Draw the full loop from "needs a person" to "process continues", across applications | Process engineer, with a domain expert |
| List the tasks: who decides, on what facts, with which actions | Process engineer, with a domain expert |
| Enable user tasks, define the groups, and build or connect the forms | .NET engineer |
| Decide where staff work: the inbox, or tasks shown in the business application | Architect |
| Provide the four-eyes rule | .NET engineer |
| Replace ticket creation by a task and connect its actions; remove the re-submit path | Process engineer |
| Decide what happens to tickets and approvals that are open at the moment of migration | Domain expert and operations |
| Retire the ticket endpoints once no front end calls them | Process engineer |

A sound order is: take one kind of exception, move it completely including the staff screen, and run it next to the old loop before you move the others.
