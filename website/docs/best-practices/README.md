# Best practices

This guide shows how to solve business process problems with Elsa 4 workflows. It is organised by problem: each page takes one thing a process has to do and says how to model it.

The guide has two readers. A **process engineer** draws the workflow. A **.NET engineer** provides the technical capabilities the workflow uses: activities, connections, functions and policies. Every page says what each of them does.

Every problem page has the same parts:

- **Problem**: what the process has to do, and what goes wrong when it is done the quick way.
- **Practice**: the rule, with a small diagram.
- **In the workflow**: the steps for the process engineer.
- **Provided by the .NET engineer**: what must be in the toolbox before those steps can be drawn.
- **Elsa 4 capabilities used**: the activities and features the page relies on.
- **Signs it is going wrong**: what you notice in workflows and runs that already exist. The first list is repaired in the workflow. The second list means a capability is missing, and the .NET engineer adds it.
- **Checks**: what a reviewer ticks before a workflow is published. The signs tell you where to look in what exists. The checks keep the same faults out of what is new.

Start with the [principles](principles.md). Then read the pages for the problems your process has.

## Before you draw

- [Scope a process before you draw it](scope-a-process.md)
- [Draw a diagram people can read](readable-diagram.md)

## Entering and leaving

- [Offer a process over HTTP](expose-http-api.md)
- [Validate input and report errors](validate-input.md)
- [Report the result to whoever started the process](notify-the-caller.md)

## Access

- [Control who may start, act, see and change](control-access.md)
- [Use the caller's identity in the process](caller-identity.md)

## Working with other systems

- [Call another system](call-a-system.md)
- [Map data between shapes](transform-data.md)
- [Start work in another domain and learn the result](hand-off-between-domains.md)

## Deciding

- [Make a business decision](decide.md)
- [Vary behaviour per product or party](vary-per-product.md)

## Structure

- [Build a process from sub-processes](compose.md)
- [Keep process context through the steps](carry-context.md)
- [Use configuration, constants and feature flags](configuration.md)
- [Handle large or sensitive values](payloads.md)

## When things go wrong

- [Tell failure from rejection](fail-and-reject.md)
- [Undo partial work](undo-partial-work.md)
- [Protect an entity from concurrent change](protect-an-entity.md)
- [Survive a repeated request](repeat-safely.md)

## Volume and people

- [Run a job over many items](process-many-items.md)
- [Hand a case to a person and continue](people-in-the-process.md)

## Keeping track

- [Leave a business audit trail](audit-trail.md)
- [Measure the process](measure-the-process.md)
- [Test a workflow and stand in for its surroundings](test-and-mock.md)

## Running and changing

- [Operate and recover runs](operate-and-recover.md)
- [Change a process that has runs in flight](change-a-running-process.md)

## Waiting, time and parallel work

- [Wait for something outside the workflow](wait-for-an-event.md)
- [Act when something takes too long](deadlines.md)
- [Do work in parallel](parallel-work.md)
- [Keep a process alive for days or months](long-running-process.md)

## For .NET engineers

- [Providing capabilities](providing-capabilities.md)

## For reviews

- [Review checklist](review-checklist.md)

## Coming from Elsa 3

- [Migrating from Elsa 3](migrating-from-elsa-3/README.md)

## Further reading

The guide stands on established practice in business process automation. These sources go deeper:

- Jan Mendling, Hajo Reijers and Wil van der Aalst, *Seven Process Modeling Guidelines*: rules for a model people can read.
- Bruce Silver, *BPMN Method and Style*: labels, hierarchy and named end states.
- Jakob Freund and Bernd Ruecker, *Real-Life BPMN*: executable models, and business against technical errors.
- The Workflow Patterns initiative: patterns for control flow, data, people and exceptions.
- The Decision Model and Notation (DMN) standard: decisions apart from the process flow.
- Gregor Hohpe and Bobby Woolf, *Enterprise Integration Patterns*: correlation, repeat-safe receivers, claim check.
- Hector Garcia-Molina and Kenneth Salem, *Sagas*: undoing completed steps.
- Marlon Dumas, Marcello La Rosa, Jan Mendling and Hajo Reijers, *Fundamentals of Business Process Management*: the lifecycle from discovery to monitoring.

## For tools

`catalogue.json` in this folder lists every page with its id, principles, capabilities and checks. It is generated from the pages, as are the review checklist and the tables on the capabilities page. Change a page, then run `python tools/docs/best-practices/generate.py`.
