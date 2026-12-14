# Principles

The pages of this guide each solve one problem. They rest on nine principles. If no page covers a situation, use these principles to decide.

The guide in one sentence: **a diagram reads as the business procedure, and the owner of each part outside the procedure supplies it once.**

## 1. The diagram is the business procedure

`diagram-is-the-procedure`

A person who knows the business but not the host can read the diagram. That person can say: "Yes, that is how we do this case." Each step is a step that the business names. Each arrow is a word that the business uses: "then", "if accepted", "otherwise".

The business does not name steps such as "get an address", "get a token", "copy a value" or "check that a call worked". Each of these belongs inside an activity, a connection or the host.

Test: count the steps in the diagram. Then count the steps in the procedure as the business describes it. The two numbers should be almost the same.

Pages: [Call another system](call-a-system.md), [Build a process from sub-processes](compose.md), [Tell failure from rejection](fail-and-reject.md).

## 2. Routing and criteria belong together

`routing-and-criteria-together`

A decision has routing and criteria. The routing is what happens after each answer. The criteria are how the decision gets the answer. The diagram shows the routing. The criteria are in one place. A domain expert can open that place from the diagram and read it without help.

If the criteria are in a script, in settings or in a database procedure, their owners cannot review them.

Page: [Make a business decision](decide.md).

## 3. A technical failure and a business rejection are different results

`failure-and-rejection-differ`

A rejection means that the step worked and the answer is "no". A failure means that the step did not work. A rejection is an outcome with a business name, and the diagram shows what follows. A failure is a [fault](../glossary.md#fault). The diagram does not show it after every step. The incident strategy of the workflow decides what happens to the run.

Draw a failure in one place only: where the business itself must act on it. For example, a report to the caller that the process could not complete the request. Another example is the undo of steps that completed already. Such a path has a business name, such as "Could not be handled". Draw it once, at the boundary of the process, not after each step.

Pages: [Tell failure from rejection](fail-and-reject.md), [Undo partial work](undo-partial-work.md), [Report the result to whoever started the process](notify-the-caller.md).

## 4. A reusable activity is a business sub-process; an activity is a technical capability

`activity-is-a-technical-capability`

Workflow engineers draw reusable activities. A reusable activity is a sub-process with a business name, drawn as a graph. The platform team builds activities. An activity is a capability in code. For example, it calls a system, validates a message or reserves an entity. In the toolbox, both look like one step. The difference is what is inside: a reusable activity contains business steps, and an activity contains technical work.

Sometimes a reusable activity contains no business decision and has a technical input and output. Many workflows use it. Then it replaces an activity that nobody built. Ask for the activity. See [Extending the toolbox](extending-the-toolbox.md).

Pages: [Build a process from sub-processes](compose.md), [Call another system](call-a-system.md).

## 5. Pass data narrowly and let the host carry context

`pass-data-narrowly`

A step receives what it needs and returns what it makes. Do not pass a value "because a later step may need it". Do not let one object grow as it goes through every step.

The host knows who started the run, which request the run belongs to, where it is, and what happened until now. Read these from the host. Do not keep them yourself.

Pages: [Keep process context through the steps](carry-context.md), [Handle large or sensitive values](payloads.md).

## 6. Configuration is named, never parsed in a script

`configuration-is-named`

A workflow refers to a connection, a setting, a product or a decision by its name. The workflow engineer chooses the name from a list. A workflow does not hold addresses, credentials or identifiers as text. No script reads a block of settings and divides it into parts.

Pages: [Use configuration, constants and feature flags](configuration.md), [Call another system](call-a-system.md).

## 7. Keep work that holds no process apart from processes

`no-process-no-workflow`

A workflow is the correct tool when there is a procedure: steps in an order, decisions, waits, and failures halfway. A query that reads data and returns it has none of these. A page of API documentation also has none of these.

For such work, the first choice is an ordinary service. It is easier to build, test and run.

You can also make it a workflow. For example, a workflow can make an answer from a few calls, and you write no service. Then keep it apart:

- Put it in its own folder. Give it a name that says that it is a query or a composition, not a process.
- Do not count it as a process. Give it no process owner. Do not measure it as a process.
- The pages on calls to systems, data transformation, access and configuration still apply. The pages on rejection, undo, waits, deadlines and people do not apply.
- Keep it short. It can get a decision that is important to the business. Or it can get a step that can fail halfway and leave work to undo. Then it is a process, and all pages apply.

Keep test and mock workflows apart in the same way. They do not go to production.

Pages: [Offer a process over HTTP](expose-http-api.md), [Test a workflow and stand in for its surroundings](test-and-mock.md).

## 8. One process skeleton for many products

`vary-by-data`

If four products follow the same procedure with different rules, there is one workflow. The differences are data. For example, a row in a table, a workflow input, or a named sub-process that the run chooses. A copy of the workflow for each product starts identical. With every change, the copies become more different. In the end, nobody can say which differences are intentional.

Pages: [Vary behaviour per product or party](vary-per-product.md), [Make a business decision](decide.md).

## 9. Depend on contracts, not on internals

`depend-on-contracts`

A workflow depends on many parts that it does not own. Examples are activities, reusable activities, decision tables, other workflows, settings, connections, events and other systems. Each of these parts has a contract: its name, its inputs, its outputs and its outcomes. A workflow uses the contract and nothing behind it. The owner of each part may change all that is behind the contract, and need not tell anyone. The owner changes the contract only with a new major version.

Know which parts become fixed when you publish a workflow. Know which parts the host reads while the workflow runs. A fixed part cannot break a published workflow. A part that the host reads during the run can break it. Thus its owner changes and releases it with care.

Pages: [Keep the contracts a workflow depends on stable](keep-contracts-stable.md), [Change a process that has runs in flight](change-a-running-process.md), [Build a process from sub-processes](compose.md).

