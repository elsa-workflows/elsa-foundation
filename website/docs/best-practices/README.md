# Best practices

This guide shows how to solve business process problems with Elsa 4 workflows. It is organised by problem: each page takes one thing a process has to do and says how to model it.

The guide has two readers. A **process engineer** draws the workflow. A **.NET engineer** provides the technical capabilities the workflow uses: activities, connections, functions and policies. Every page says what each of them does.

Every problem page has the same parts: the problem, the practice, what to do in the workflow, what the .NET engineer provides, the Elsa 4 capabilities used, signs that it is going wrong, and checks for a review.

Start with the [principles](principles.md). Then read the pages for the problems your process has.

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
- [Test a workflow and stand in for its surroundings](test-and-mock.md)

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

## For tools

`catalogue.json` in this folder lists every page with its id, principles, capabilities and checks. It is generated from the pages, as are the review checklist and the tables on the capabilities page. Change a page, then run `python tools/docs/best-practices/generate.py`.
