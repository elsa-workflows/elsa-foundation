# Principles

The pages of this guide each solve one problem. They rest on nine principles. When a situation is not covered by a page, decide by these.

The guide in one sentence: **a workflow diagram reads as the business procedure, and everything that is not the business procedure is supplied once, by the party that owns it.**

## 1. The diagram is the business procedure

`diagram-is-the-procedure`

A person who knows the business and not the engine can read the diagram and say: yes, that is how we handle this case. Each box is a step the business would name. Each arrow is something the business would say: "then", "if accepted", "otherwise".

Looking up an address, fetching a token, copying a value, checking that a call worked: none of these is a step the business would name. Each belongs inside an activity, a connection or the engine.

Test: count the boxes, then count the steps in the procedure as the business describes it. The numbers should be close.

Pages: [Call another system](call-a-system.md), [Build a process from sub-processes](compose.md), [Tell failure from rejection](fail-and-reject.md).

## 2. Routing and criteria belong together

`routing-and-criteria-together`

A decision has routing (what happens after each answer) and criteria (how the answer is reached). The diagram shows the routing. The criteria live in one place that a domain expert can open from the diagram and read without help.

Criteria in a script, in settings or in a database procedure cannot be reviewed by the people who own them.

Page: [Make a business decision](decide.md).

## 3. A technical failure and a business rejection are different results

`failure-and-rejection-differ`

A rejection means the step worked and the answer is no. A failure means the step did not work. A rejection is an outcome with a business name, and the diagram shows what follows. A failure is a [fault](../glossary.md#fault). The diagram does not draw it after every step; the workflow's incident strategy decides what happens to the run.

A failure is drawn in one place only: where the business itself must act on it. Examples are a report to the caller that the request could not be handled, and the undo of steps that already completed. Such a path has a business name, such as "Could not be handled", and it is drawn once, at the boundary of the process, not after each step.

Pages: [Tell failure from rejection](fail-and-reject.md), [Undo partial work](undo-partial-work.md), [Report the result to whoever started the process](notify-the-caller.md).

## 4. A reusable activity is a business sub-process; an activity is a technical capability

`activity-is-a-technical-capability`

Workflow engineers draw reusable activities: sub-processes with a business name, drawn as a graph. The platform team builds activities: capabilities in code, such as calling a system, validating a message or reserving an entity. In the toolbox both look like one step. The difference is what is inside: a reusable activity holds business steps, an activity holds technical work.

When a reusable activity contains no business decision, has a technical input and output and is called from many places, it is standing in for an activity that nobody built. Ask for the activity. See [Extending the toolbox](extending-the-toolbox.md).

Pages: [Build a process from sub-processes](compose.md), [Call another system](call-a-system.md).

## 5. Pass data narrowly and let the engine carry context

`pass-data-narrowly`

A step receives what it needs and returns what it produces. Nothing is passed along "because a later step may need it", and no single object grows as it travels through every step.

Who started the run, which request it belongs to, where it is and what happened so far are things the engine knows. Read them from the engine; do not maintain them by hand.

Pages: [Keep process context through the steps](carry-context.md), [Handle large or sensitive values](payloads.md).

## 6. Configuration is named, never parsed in a script

`configuration-is-named`

A workflow refers to a connection, a setting, a product or a decision by its name, chosen from a list. It does not hold addresses, credentials or identifiers as text, and no script reads a block of settings and takes it apart.

Pages: [Use configuration, constants and feature flags](configuration.md), [Call another system](call-a-system.md).

## 7. Keep work that holds no process apart from processes

`no-process-no-workflow`

A workflow earns its place when there is a procedure: steps in an order, decisions, waiting, things that can go wrong halfway. A query that reads data and returns it has none of these. Neither does a page of API documentation.

The first choice for such work is an ordinary service. It is simpler to build, test and run.

You can also build it as a workflow, for example to compose an answer from a few calls without writing a service. Then keep it apart:

- Put it in its own folder and give it a name that says it is a query or a composition, not a process.
- Do not count it as a process, give it no process owner, and do not measure it as one.
- The pages on calling systems, transforming data, access and configuration still apply. The pages on rejection, undo, waiting, deadlines and people do not.
- Keep it short. When it gains a decision the business cares about, or a step that can fail halfway with something to undo, it has become a process and all pages apply.

Test and mock workflows are kept apart in the same way, and do not go to production.

Pages: [Offer a process over HTTP](expose-http-api.md), [Test a workflow and stand in for its surroundings](test-and-mock.md).

## 8. One process skeleton for many products

`vary-by-data`

When four products follow the same procedure with different rules, there is one workflow and the differences are data: a row in a table, a parameter, a named sub-process chosen at run time. A copy of the workflow per product starts identical and drifts apart with every change, until nobody can say which differences are intended.

Pages: [Vary behaviour per product or party](vary-per-product.md), [Make a business decision](decide.md).

## 9. Depend on contracts, not on internals

`depend-on-contracts`

A workflow depends on many things it does not own: activities, reusable activities, decision tables, other workflows, settings, connections, events and other systems. Each of these has a contract: its name, its inputs, its outputs and its outcomes. A workflow uses the contract and nothing behind it. The owner of each part may change everything behind the contract without telling anyone, and changes the contract only with a new major version.

Know which parts are fixed when a workflow is published and which are read while it runs. A fixed part cannot break a published workflow. A part that is read while the workflow runs can, so it is changed and released with care.

Pages: [Keep the contracts a workflow depends on stable](keep-contracts-stable.md), [Change a process that has runs in flight](change-a-running-process.md), [Build a process from sub-processes](compose.md).

