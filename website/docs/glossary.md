# Glossary

The words this documentation uses for building and running workflows, in plain terms. The [best-practices guide](best-practices/README.md) and the technical pages use them in the same sense.

## Activity

A step in the toolbox that is built in code, such as **Send HTTP Request**, or "Get policy" at an insurer. It has typed inputs, a typed result and declared outcomes. The workflow engineer uses it; the platform team builds it. An activity has a version. A published workflow keeps using the newest installed version with the same major number.

## Building block

Anything a workflow needs that is not drawn in the workflow itself: an activity, a connection, a host function, a script library, a pick list, a permission, a setting. See [Extending the toolbox](best-practices/extending-the-toolbox.md).

## Connection

The address and credentials of another system, kept by the host under a name. A step selects the connection by name and never holds the address or the credentials itself.

## Correlation id

A business key on a run, such as an order number, a case number or a policy number. It is set with **Set Correlation Id**, or passed to a run that another workflow starts. It finds the runs that belong to a case, and a waiting step can use it to match a message to the right run.

## Decision table

A table of rules, kept apart from the workflow, that a domain expert can read and test. **Evaluate Decision** runs it. A published workflow keeps the version of the table it was published with.

## Default host

The Elsa 4 server as it ships, on the workflow kernel. A page marks a capability *Not yet run by the default host* when the default host refuses a workflow that uses it.

## Fault

What a step reports when it did not work: a system did not answer, a value had the wrong type. A fault is not a business answer. The workflow's incident strategy decides what happens to the run. See [Tell failure from rejection](best-practices/fail-and-reject.md).

## Host function

A named value or a small function that the platform team makes available to expressions under a namespace, such as a setting. It takes and returns plain data and is read when the step runs.

## Incident

The record of a fault in a run: which step, what went wrong, and what was done about it. Operators see incidents on the run.

## Incident strategy

The setting on a workflow that decides what a fault does to the run: stop the run, or record the incident and carry on.

## Operation key

A fixed key that the engine gives each step. It stays the same when the step runs again after a crash. An activity that writes to another system sends it along, so that the other system can ignore the repeat. The canvas does not show whether an activity uses it, so an activity that does says so in its description: "safe to repeat".

## Outcome

A named answer of a step, such as "Found" and "Not found", or "Approved" and "Rejected". Each outcome is a path in the diagram.

## Persistence mode

The setting on a workflow that decides how often a run saves its state while it runs.

## Platform team

The people who maintain an organisation's Elsa host and build its building blocks. Today they build them in .NET. An organisation can let workflow engineers build some building blocks too, through a reviewed pipeline.

## Reusable activity

A sub-process drawn in the designer and published with a business name and a version, so that other workflows use it as one step. A published workflow keeps the version it was published with.

## Script library

A file of shared functions that expressions call under a namespace. The host loads it. A change reaches every workflow that calls it from the next start of the host.

## Standalone trigger

A way into a workflow that is configured apart from the diagram, such as an HTTP route or a schedule, with its own grants for who may start it.

## System of record

The system that owns a business fact, such as the order system for an order, or the policy administration for an insurance policy. A workflow asks it and writes to it. The workflow is not the system of record itself.

## Workflow engineer

The person who draws the workflow and owns its diagram. The best-practices guide is written for this reader.
