# Best practices

This guide shows how to solve the problems of a business process with Elsa 4 workflows. Each page takes one thing that a process must do and tells how to model it in a workflow.

The guide is for the **workflow engineer**: the person who draws the workflow. Some practices need [building blocks](extending-the-toolbox.md) that the diagram does not show: activities built in code, connections, functions, permissions and settings. Each page names the building blocks that it needs and when you need them. Then you know what to ask for. The platform team builds these building blocks. [Building capabilities](../solution/building-capabilities.md), in [Building and running](../solution/README.md), tells the platform team what each page asks of it. The [glossary](../glossary.md) explains the words.

The Elsa 4 documentation has three layers. Reference tells what exists. [Building and running](../solution/README.md) tells how the platform team builds building blocks, and how it configures and tests a solution. This guide tells how to model business problems. Detail about the build is in Building and running, not here.

Every problem page has the same parts:

- **Problem**: what the process must do, and what fails with the quick way.
- **What Elsa 4 does for you**: what Elsa 4 already does or keeps, so that nobody draws it again.
- **Practice**: the rule, with a small diagram, and a table where you must choose.
- **Why**: what the practice protects.
- **Rules**: the rules that follow from it.
- **In the workflow**: the steps in the designer.
- **Building blocks**: what must be in the toolbox or around the process, and the sign that it is missing.
- **Elsa 4 capabilities used**: the activities and features that the page relies on. An activity links to its page in the [reference](../reference/README.md). The page describes a capability marked *Not yet run by the default host* in its designed form. The default host refuses it today.
- **Checks**: what a reviewer ticks before someone publishes a workflow. The same checks find the problems in workflows that already exist.

The guide is for any business process. Its examples come from an insurance company, such as a policy, a claim or an application. One domain lets the examples connect across pages. The practices do not depend on that domain.

Start with the [principles](principles.md). Then read the pages for the problems of your process.

AI assistants can also read the guide. Take the pages that your organisation needs. Let your own assistant make its skills from them, for example to draw workflows, to ask for building blocks or to review. `catalogue.json` gives every page in a form that a tool can read. The guide follows what Elsa 4 offers. When a capability changes, the pages that name it change with it.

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
- [Keep large and sensitive values safe](payloads.md)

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

- [Keep the contracts a workflow depends on stable](keep-contracts-stable.md)
- [Change a process that has runs in flight](change-a-running-process.md)
- [Operate and recover runs](operate-and-recover.md)

## Waiting, time and parallel work

- [Wait for something outside the workflow](wait-for-an-event.md)
- [Act when something takes too long](deadlines.md)
- [Do work in parallel](parallel-work.md)
- [Keep a process alive for days or months](long-running-process.md)

## Building blocks

- [Extending the toolbox](extending-the-toolbox.md)
- [Building capabilities](../solution/building-capabilities.md)

## For reviews

- [Review checklist](review-checklist.md)

## Coming from Elsa 3

- [Migrating from Elsa 3](migrating-from-elsa-3/README.md)

## Further reading

The guide rests on established practice in business process automation. These sources give more detail:

- Jan Mendling, Hajo Reijers and Wil van der Aalst, *Seven Process Modeling Guidelines*: rules for a model people can read.
- Bruce Silver, *BPMN Method and Style*: labels, hierarchy and named end states.
- Jakob Freund and Bernd Ruecker, *Real-Life BPMN*: executable models, and business against technical errors.
- The Workflow Patterns initiative: patterns for control flow, data, people and exceptions.
- The Decision Model and Notation (DMN) standard: decisions apart from the process flow.
- Gregor Hohpe and Bobby Woolf, *Enterprise Integration Patterns*: correlation, repeat-safe receivers, claim check.
- Hector Garcia-Molina and Kenneth Salem, *Sagas*: undoing completed steps.
- Marlon Dumas, Marcello La Rosa, Jan Mendling and Hajo Reijers, *Fundamentals of Business Process Management*: the lifecycle from discovery to monitoring.

## For tools

`catalogue.json` in this folder lists every page with its id, principles, capabilities, building blocks and checks. It also lists the capabilities that the default host does not run yet. A script makes `catalogue.json` from the pages. The same script makes this index, the review checklist and the tables on Building capabilities. Change a page. Then run `python tools/docs/best-practices/generate.py`.
