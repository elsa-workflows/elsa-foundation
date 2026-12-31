# Elsa Foundation docs

Start here if you are a developer who wants to run, understand or contribute to Elsa 4. The pages are grouped by what you are trying to do.

> **Two terms you will see:** the **glossary** is where each concept is defined once; other pages summarise and link back. The **constitution** is the pair of rule files under `.specify/memory/` that hold the architecture gates a change must pass. Use these docs to learn; use the constitution when a review points you at a gate.

## Run it

- [Try a preview](try-a-preview.md): a matching server and Studio on PostgreSQL, for testing before 4.0.
- [Docker Hub quickstart](docker-hub-quickstart.md): run the prebuilt images with plain `docker run`, supply your own `shells.json`, and see how Studio feature toggles are saved.
- [Docker and compose](docker.md): the production image for Elsa.Workbench, and the PostgreSQL + Elsa.Workbench + Elsa Studio reference stack.
- [Studio themes](../studio/docs/themes.md): create a theme with your own colors and logo, and install it in a Studio host or image. [Branding](../studio/docs/branding.md) covers the product name, the links and the sign-in page.
- [PostgreSQL tuning](postgresql-tuning.md): one connection string, the defaults it turns on, the settings that override them, and what a host reaches.
- [SQL Server and MySQL](sql-server-and-mysql.md): selecting either one, and what the database needs first.
- [Azure databases without a password](azure-database-identity.md): signing in with a managed identity or workload identity.
- [APIs that need a Microsoft Entra token](../modules/Connections/src/AzureIdentity/README.md): calling them from a workflow as the host's managed identity or workload identity.

## Understand it

Read these roughly in order:

1. [Architecture tour](architecture-tour.md): what Elsa 4 is made of and the patterns that hold it together.
2. [How a workflow executes](how-a-workflow-executes.md): one request followed from the server's entry point to a saved checkpoint.
3. [Seams and bridges](seams.md): a worked example of how the activities and workflows domains connect.
4. [Runtime fault behaviour](runtime-fault-behavior.md): what happens when an activity throws versus when a runtime handler throws, and the defaults behind each.
5. [Variable lifecycle](runtime-variable-lifecycle.md): per-variable versions, read sets, the commit rule, lost-update warnings and script writes.
6. [Recovering after a crash](runtime-durable-resumption.md): durable storage versus durable resumption, crash windows A/B/C, and the at-least-once delivery rule.
7. [Durable timers](runtime-durable-timers.md): the `Delay` activity, the durable timer store and pump, why firing is safe to repeat, and the at-least-once guarantee of Timer/Cron start triggers.
8. [Bookmark expiration](bookmark-expiration.md): the `ExpiresAt` cut-off, why it is not a timeout, and examples of finite and indefinite waits.

Looking ahead: the [engine walkthrough](https://vowful-mustard-pd8t.here.now/) is an interactive tour of the proposed clean-slate execution engine. It is a design under review, not the architecture the pages above describe.

## Build human work into a workflow

- [Named blocks](named-blocks.md): group steps into named Sequence, Flowchart and BPMN blocks, extract and ungroup them, and promote a block to a reusable activity.
- [User Tasks](user-tasks.md): browse the task inbox and author reusable forms. Includes the classic workflow-task integration guide.
- [Pace calls to an external endpoint](paced-calls.md): one limit for the calls of all workflows and hosts, waiting out an outage, and what happens after a lost answer.

## Rules to follow

- [Serialization rule](serialization.md): how payloads must be serialised, and the exceptions.

## Operate it

- [Monitor an Elsa host](monitoring.md): sending the metrics of a host to Prometheus, Azure Monitor or another OpenTelemetry tool, and the alerts worth having.
- [Workload classes](workload-classes.md): keeping other workflows fast while a large batch runs.
- [Foundation host package feeds](foundation-host-feeds.md): pointing `Elsa.Foundation.Host` at a directory or remote NuGet feed, and why a wildcard include pattern finds nothing on a remote feed.
- [Secrets key rotation](secrets-key-rotation.md): rotating the key that protects stored secrets.

## Look things up

| You need… | Go to |
|---|---|
| A framework term | [Root glossary](glossary/root.md) |
| An Elsa term | [Elsa glossary](glossary/elsa.md) |
| Step-by-step task descriptions (tool-neutral, usable by people and AI assistants) | [Skill catalog](skills/catalog.md) |
| Ideas for a first question to ask about the repo | [First-user prompt options](reference/first-user-prompts.md) |
| Worked examples, case studies and walkthroughs | [Reference docs](reference/README.md) |
| Repo maps and what the generated maps should contain, and where to read or generate them | [Maps index](maps/README.md) |

## How these docs are organised

- Define each concept once, in the glossary. Other pages may summarise briefly, then link to it.
- The constitution's open work goes in GitHub issues, not in the gate text.
- Worked examples and long walkthroughs go in reference docs, not in the gate text.
