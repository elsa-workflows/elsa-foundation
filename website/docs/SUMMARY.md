# Summary

* [Elsa 4 documentation](README.md)
* [Glossary](glossary.md)

## Getting started

* [Run and understand the server](essentials/README.md)
  * [Try Elsa locally](essentials/quickstart.md)
  * [Your first workflow](essentials/first-workflow.md)
  * [Import an Elsa 3 workflow](essentials/import-elsa-3.md)
  * [Workflow execution](essentials/workflow-execution.md)
  * [Persistence modes](essentials/persistence-modes.md)
  * [Undo completed steps with a compensation scope](essentials/compensation.md)
* [Elsa Studio](studio/README.md)
  * [Organizing workflows](studio/organizing-workflows.md)

## Reference

<!-- The Reference layer (what exists: activities, inputs, outcomes, settings, limits) goes here. -->

## Building and running

* [Building and running](solution/README.md)
  * [Building capabilities](solution/building-capabilities.md)
  * [The repository of an Elsa 4 solution](solution/repository.md)
  * [Testing an Elsa 4 solution](solution/testing.md)
* [Optional modules](extensions/README.md)

## Best practices

* [Best practices](best-practices/README.md)
  * [Principles](best-practices/principles.md)
  * [Scope a process before you draw it](best-practices/scope-a-process.md)
  * [Draw a diagram people can read](best-practices/readable-diagram.md)
  * [Offer a process over HTTP](best-practices/expose-http-api.md)
  * [Validate input and report errors](best-practices/validate-input.md)
  * [Report the result to whoever started the process](best-practices/notify-the-caller.md)
  * [Control who may start, act, see and change](best-practices/control-access.md)
  * [Use the caller's identity in the process](best-practices/caller-identity.md)
  * [Call another system](best-practices/call-a-system.md)
  * [Map data between shapes](best-practices/transform-data.md)
  * [Start work in another domain and learn the result](best-practices/hand-off-between-domains.md)
  * [Make a business decision](best-practices/decide.md)
  * [Vary behaviour per product or party](best-practices/vary-per-product.md)
  * [Build a process from sub-processes](best-practices/compose.md)
  * [Keep process context through the steps](best-practices/carry-context.md)
  * [Use configuration, constants and feature flags](best-practices/configuration.md)
  * [Handle large or sensitive values](best-practices/payloads.md)
  * [Tell failure from rejection](best-practices/fail-and-reject.md)
  * [Undo partial work](best-practices/undo-partial-work.md)
  * [Protect an entity from concurrent change](best-practices/protect-an-entity.md)
  * [Survive a repeated request](best-practices/repeat-safely.md)
  * [Run a job over many items](best-practices/process-many-items.md)
  * [Hand a case to a person and continue](best-practices/people-in-the-process.md)
  * [Leave a business audit trail](best-practices/audit-trail.md)
  * [Measure the process](best-practices/measure-the-process.md)
  * [Test a workflow and stand in for its surroundings](best-practices/test-and-mock.md)
  * [Keep the contracts a workflow depends on stable](best-practices/keep-contracts-stable.md)
  * [Change a process that has runs in flight](best-practices/change-a-running-process.md)
  * [Operate and recover runs](best-practices/operate-and-recover.md)
  * [Wait for something outside the workflow](best-practices/wait-for-an-event.md)
  * [Act when something takes too long](best-practices/deadlines.md)
  * [Do work in parallel](best-practices/parallel-work.md)
  * [Keep a process alive for days or months](best-practices/long-running-process.md)
  * [Extending the toolbox](best-practices/extending-the-toolbox.md)
  * [Review checklist](best-practices/review-checklist.md)
  * [Migrating from Elsa 3](best-practices/migrating-from-elsa-3/README.md)
    * [HTTP endpoints](best-practices/migrating-from-elsa-3/expose-http-api.md)
    * [Input validation](best-practices/migrating-from-elsa-3/validate-input.md)
    * [Reporting the result](best-practices/migrating-from-elsa-3/notify-the-caller.md)
    * [Access to processes](best-practices/migrating-from-elsa-3/control-access.md)
    * [The caller's identity](best-practices/migrating-from-elsa-3/caller-identity.md)
    * [Calls to other systems](best-practices/migrating-from-elsa-3/call-a-system.md)
    * [Data mapping](best-practices/migrating-from-elsa-3/transform-data.md)
    * [Hand-offs between domains](best-practices/migrating-from-elsa-3/hand-off-between-domains.md)
    * [Business decisions](best-practices/migrating-from-elsa-3/decide.md)
    * [Variation per product or party](best-practices/migrating-from-elsa-3/vary-per-product.md)
    * [Sub-processes](best-practices/migrating-from-elsa-3/compose.md)
    * [Process context](best-practices/migrating-from-elsa-3/carry-context.md)
    * [Configuration, constants and feature flags](best-practices/migrating-from-elsa-3/configuration.md)
    * [Large and sensitive values](best-practices/migrating-from-elsa-3/payloads.md)
    * [Failure and rejection](best-practices/migrating-from-elsa-3/fail-and-reject.md)
    * [Partial work](best-practices/migrating-from-elsa-3/undo-partial-work.md)
    * [Protecting an entity](best-practices/migrating-from-elsa-3/protect-an-entity.md)
    * [Repeated requests](best-practices/migrating-from-elsa-3/repeat-safely.md)
    * [Jobs over many items](best-practices/migrating-from-elsa-3/process-many-items.md)
    * [People in the process](best-practices/migrating-from-elsa-3/people-in-the-process.md)
    * [Audit trail](best-practices/migrating-from-elsa-3/audit-trail.md)
    * [Tests and mocks](best-practices/migrating-from-elsa-3/test-and-mock.md)

## Contributing

* [Contribute documentation](contributing/README.md)
