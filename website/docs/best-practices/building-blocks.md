# Catalogue of building blocks

This page lists what engineers can add to Elsa 4 in code. Use it together with the request on [Ask for a building block](ask-for-a-building-block.md). Each entry tells what to add to that request, and how you use the building block after that.

In most organisations, the platform team builds them. Their page is [Building capabilities](../solution/building-capabilities.md).

| You need | Ask for |
|---|---|
| Something from another system | [Integration activity](#integration-activity) |
| A calculation or a check with its own answers | [Business activity](#business-activity) |
| A decision that a table cannot hold | [Decision activity](#decision-activity) |
| To reverse a change | [Undo activity](#undo-activity) |
| The same beginning and end around the work of several processes | [Scope activity](#scope-activity) |
| A small calculation inside a field | [Function](#function) |
| A fixed list to choose from | [Pick list](#pick-list) |
| A process that starts from something new | [Trigger](#trigger) |
| News from outside about an open case | [Event source](#event-source) |
| A rule about how many cases can be open | [Start rule](#start-rule) |
| Another reaction to failures | [Reaction to a failure](#reaction-to-a-failure) |
| A rule that every workflow must follow | [Check on workflows](#check-on-workflows) |
| Work outside the process, after something happens in Elsa | [Reaction to an Elsa event](#reaction-to-an-elsa-event) |

## Integration activity

A step that uses another system, such as "Book a delivery". It hides the address, the login and the technical answers. Engineers also call it a connector activity.

- **Ask for it when:** a process reads from another system, or changes something there.
- **Add to your request:** which failures can disappear by themselves, and how long the business can wait. Also give the number that shows a repeat, such as the order number. If the work takes long, also ask for a step that reads its status.
- **How you use it:** place the step, choose the connection by name, and connect each answer. The address and the login are not in your diagram.
- **Know this:** the engineer decides how often the activity repeats a failed call. Ask for the number. If you use the step in a race or on parallel paths, ask that it runs in the background. Elsa 4 has ready connectors for Slack and Microsoft 365, and **[Send HTTP Request](../reference/activities/http/send-http-request.md)** for a prototype.

## Business activity

A step that does one piece of business work inside Elsa, such as "Calculate delivery date".

- **Ask for it when:** a calculation or a check needs a script, and somebody in the business would name it.
- **Add to your request:** three examples with their expected result, including one difficult case.
- **How you use it:** place the step and connect its answers. Later steps can use its result by name.
- **Know this:** if it contains a rule that the business changes often, use a decision table.

## Decision activity

A step that gives a business answer that a table cannot give, for example because a model or another service decides.

- **Ask for it when:** the rules need a calculation, a model or an external service. Also ask for it when the default host does not run **Evaluate Decision** in your process. See [Keep decision rules out of the flow](keep-rules-out-of-the-flow.md).
- **Add to your request:** every possible answer, and the reasons and the version of the rules in the result. Also say who owns the rules.
- **How you use it:** connect one path for each answer. Record the reasons and the version.
- **Know this:** "cannot decide" is also an answer. Send it to a person.

## Undo activity

The reverse of a step that changes something, such as "Cancel delivery".

- **Ask for it when:** a later step can still fail. Ask for it together with the step that it reverses.
- **Add to your request:** until when the undo is possible, what it costs, and who completes it if it fails.
- **How you use it:** place it on the path that goes back. See [Stay consistent across systems](stay-consistent.md).
- **Know this:** it must do no harm if there is nothing to undo, or if it runs twice. It finds the work by the business key.

## Scope activity

A step that contains other steps, and adds the same beginning and end around them. An example is "Hold seat": it reserves, runs your steps, and releases.

- **Ask for it when:** several processes repeat the same beginning and end around their work.
- **Add to your request:** what happens at the start, and what happens at each kind of end: completed, refused, failed and cancelled.
- **How you use it:** place your steps inside it.
- **Know this:** today it cannot promise its end. After a cancel, no end step runs. After a failure, the run can stop before the end step completes. A scope activity with its own connection is refused. *Not yet run by the default host.*

**Until then:** if the end must happen, use an outer workflow. See [Protect an item from concurrent change](protect-an-item.md).

## Function

A named calculation that you use in an expression, such as `shop.workingDays(…)`. An engineer writes it in .NET, or in JavaScript as part of a library.

- **Ask for it when:** the same expression is in several places, or a workflow needs a setting of the organisation.
- **Add to your request:** the name, the values that go in, and examples with the expected result.
- **How you use it:** type its name in a JavaScript expression.
- **Know this:** it has no path of its own. If the answer changes the route in a way that the business discusses, ask for a [business activity](#business-activity).

## Pick list

A list of valid values in a field of a step, such as product groups.

- **Ask for it when:** people type a value by hand, and a mistake shows only when the case runs.
- **Add to your request:** where the list comes from, and who maintains it.
- **How you use it:** choose a value. You do not type it.
- **Know this:** the list helps you when you design. It does not check values that arrive when a case runs.

## Trigger

A new way to start a process, such as a message on a queue or a file that arrives.

- **Ask for it when:** a process starts on a timer only to look if something arrived.
- **Add to your request:** what counts as one start, which data it brings, how you recognise a repeat, and what the sender hears.
- **How you use it:** ask which form you get. Place it as the first step, or connect it to your workflow in the list of triggers.
- **Know this:** it only starts new cases. For news about an open case, ask for an [event source](#event-source).

## Event source

Code that receives a message from outside and sends it as an event in Elsa. An example is the news that a parcel is delivered.

- **Ask for it when:** another system sends news about a case that is already open.
- **Add to your request:** the name of the event, the reference of the case, its data, and how to recognise a repeat.
- **How you use it:** wait with **[Event](../reference/activities/primitives/event.md)**. The source itself is not in the diagram.
- **Know this:** Elsa does not keep an event if no case waits for it. See [Communicate with others outside the process](communicate-with-others.md).

## Start rule

A rule that refuses a new case while another one is open. Elsa 4 calls it an activation strategy. It has three ready rules, and an engineer can add one, such as "one open case per customer".

- **Ask for it when:** the three rules in [Activation strategies](../essentials/activation-strategies.md) do not fit.
- **Add to your request:** which cases exclude each other, and what the sender hears after a refusal.
- **How you use it:** choose the rule in the settings of the workflow.
- **Know this:** a refused start does not wait. The rule sees only the correlation id, not the other inputs. So the correlation id must contain the customer number. Such a rule does not work with a start by HTTP Endpoint, Timer, Cron or your own trigger.

## Reaction to a failure

What Elsa does with a case after a step fails. Elsa 4 calls it an incident strategy. It has three: **Fault**, **Continue with incidents** and **Wait for retry**.

- **Ask for it when:** none of the forms below fits. They answer most needs.
- **Add to your request:** what the business does after the failure, and who does it.
- **How you use it:** choose the strategy in the settings of the workflow.
- **Know this:** engineers can write their own incident strategy, but the default host refuses to publish a workflow with it. *Not yet run by the default host.*

**Until then:** use one of these forms:

| You want | Use |
|---|---|
| To repeat a step | Ask for more attempts inside the [integration activity](#integration-activity) |
| A person who repairs the cause, and then the case continues | The ready strategy **Wait for retry** |
| Another path after a failure | Ask for an answer, such as "Not available" |
| To inform somebody, or to undo | An outer workflow. See [Separate refusals, exceptions and failures](refusals-exceptions-failures.md) |
| A signal to the team that repairs | Ask the platform team for an alert on incidents |

## Check on workflows

A rule that Elsa applies to each workflow, such as "every workflow has a named end".

- **Ask for it when:** a reviewer finds the same mistake again and again, and a computer can see it.
- **Add to your request:** the rule, one correct example, one wrong example, and the text of the message.
- **How you use it:** the designer shows the message. An error stops publishing, and a warning does not. Say in your request which one you want.
- **Know this:** the check sees the steps and their settings. It does not see the names of steps, the description or the tags. The platform team can check those in the pipeline.

## Reaction to an Elsa event

Code outside your process that reacts to something in Elsa. An example is a record in another system when somebody discards a draft.

- **Ask for it when:** something must happen for every workflow, and it is not part of a business process.
- **Add to your request:** the event, what must happen, and what happens if the reaction fails.
- **How you use it:** you do nothing in the diagram. So write in the description of the workflow that it exists.
- **Know this:** Elsa 4 has such events when somebody saves or discards a draft of a workflow. If the reaction fails, Elsa logs it and does not try again. We found no event for a run that ends or fails. To react to the end of a case, use a last step with **[Publish Event](../reference/activities/primitives/publish-event.md)**, or an outer workflow.

Never put a part of the business process in such a reaction. Nobody can see it in the diagram.

## Parts around a building block

The platform team configures these parts. They need no code:

| Part | Ask for it when | Give |
|---|---|---|
| **Connection** | A step uses another system | The system, and the environments |
| **Setting** | A value can change without a change of the process, such as a period | The name, the value and its owner |
| **Permission** | Only some people can start or see something | The role and what it can do |
| **Group** | A team gets tasks | The team and its members |
