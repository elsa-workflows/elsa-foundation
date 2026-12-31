# Glossary

This page explains, in plain words, the terms that this documentation uses to build and run workflows. The [best-practices guide](best-practices/README.md) and the technical pages use these terms with the same meaning.

## Activity

A kind of step in the toolbox, built in code. Examples are **Send HTTP Request**, or "Get policy" in an insurance company. An activity has typed inputs, a typed result and declared outcomes. The platform team builds it. The workflow engineer places it in a workflow as a step. An activity has a version. A published workflow uses the newest installed version with the same major number.

## Building block

Anything that a workflow needs and that its diagram does not show. Examples are an activity, a connection, a host function, a script library, a pick list, a permission and a setting. See [Catalogue of building blocks](best-practices/building-blocks.md).

## Case

One piece of business work that a process carries out, such as one order, one repair or one permit request. In Elsa 4, a run carries out the case. One case can have more than one run.

## Connection

The named address and credentials of another system. The host keeps the connection. A step selects the connection by its name. The step never holds the address or the credentials.

## Correlation id

A business key on a run, such as an order number, a case number or a policy number. **Set Correlation Id** sets it. A workflow can also give it to a run that the workflow dispatches. A start through the runtime API or an event can give one too. Use it to find the runs that belong to a case. A waiting Event can use it to match an event that **Publish Event** sends with the same correlation id to the correct run.

## Decision table

A table of rules that a domain expert can read and test. The table is separate from the workflow. **Evaluate Decision** runs it. A published workflow stays on the version of the table that it had when you published it.

## Default host

The workflow engine, which every Elsa 4 host runs workflows on, with the modules that the platform team composes into the host. A page names a module that the host must compose, such as decisions, user tasks or connections, as a Host setting building block. If the engine or its API refuses a capability, or does not serve it, even when its module is composed, a page marks that capability *Not yet run by the default host*.

## Fault

The record that a step did not work, for example because a system did not answer or a value had the wrong type. "The step faults" has the same meaning. A fault is not a business answer. The incident strategy of the workflow decides what happens to the run. See [Separate refusals, exceptions and failures](best-practices/refusals-exceptions-failures.md).

## Host function

A named value or a small function, such as a setting, that the platform team gives to JavaScript expressions under a namespace. It takes and returns plain data. A step reads it when the step runs.

## Incident

The record of a fault on a run, for the operator. It tells which step faulted, what failed, and the action that followed. The operator sees incidents on the run.

## Incident strategy

The setting on a workflow that decides what a fault does to the run. The run stops. Or the host records the incident, the faulted step ends with no outcome, and the other paths of the run go on. Or the failed step waits until an operator retries it.

## Operation key

The fixed key that the host gives each step. The key stays the same when the step runs again after the host stops unexpectedly. An activity that writes to another system sends the key with its call, so that the other system can ignore the repeat. The canvas does not show whether an activity uses the key. The platform team writes "safe to repeat" in the description of an activity that uses it. **Send HTTP Request** sends the key in the `Idempotency-Key` header, unless the step sets that header.

## Outcome

A named answer of a step, such as "Found" and "Not found", or "Approved" and "Rejected". A path in the diagram leaves the step from each outcome.

## Persistence mode

The setting on a workflow that decides how often a run saves its state while it runs.

## Platform team

The people who maintain the Elsa host of an organisation and build its building blocks. Today they build them in .NET. An organisation can let workflow engineers build some building blocks too, through a pipeline with a review.

## Reusable activity

A sub-process drawn in the designer and published with a business name and a version. Other workflows use it as one step. A published workflow stays on the version that it had when you published it.

## Script library

A file of shared functions that expressions call under a namespace. The host loads the file. After a change, every workflow that calls the library gets the change when the shell starts again, for example after a restart of the host.

## Standalone trigger

A way to start a run that you configure outside the diagram, such as an HTTP route or a schedule. It has its own grants for who can start the run.

## System of record

The system that owns a business fact, such as the order system for an order, or the policy administration for an insurance policy. A workflow reads from it and writes to it. The workflow is not the system of record.

## Workflow engineer

The person who draws the workflow and owns its diagram. The best-practices guide is for this reader.
