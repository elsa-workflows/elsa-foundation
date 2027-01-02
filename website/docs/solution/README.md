# Building and running

An Elsa 4 solution is what an organisation builds on Elsa. It contains the features of the organisation, the composition of its host, its settings and its workflows. This section is for the **platform team**. The platform team builds the building blocks, configures the solution and tests it. The section is also a source for the AI skills that the platform team gives to workflow engineers.

Workflow engineers receive the solution ready to use. They draw workflows with the building blocks that the solution gives.

## Pages

- [Building capabilities](building-capabilities.md): how to build good activities, connector activities, connections, host functions and other building blocks. It also lists what the modelling practices ask of you.
- [The repository of an Elsa 4 solution](repository.md): what the repository holds, and what it does not hold.
- The subjects that more than one workflow shares: [HTTP APIs](expose-http-api.md), [input checks](validate-input.md), [access](control-access.md), [the identity of the caller](caller-identity.md), [calls to other systems](call-a-system.md), [data in another shape](transform-data.md), [settings](configuration.md), [large and secret values](payloads.md) and [stable contracts](keep-contracts-stable.md).
- [Test a workflow](test-and-mock.md) and [operate and recover runs](operate-and-recover.md).
- [Testing an Elsa 4 solution](testing.md): unit tests, workflow tests and integration tests against the composition in `shells.json`.

## The three layers of the documentation

The Elsa 4 documentation has three layers. Each layer answers one question of a reader:

| Layer | Question | Reader |
|---|---|---|
| [Reference](../reference/README.md) | What exists: activities, inputs, outcomes, settings and limits | Everyone |
| Building and running (this section) | How to build building blocks, and how to configure and test a solution | The platform team |
| [Best practices](../best-practices/README.md) | How to model a business problem as a workflow | The workflow engineer |

The best-practices guide tells which part of a pattern needs a building block. This section tells how to build it. The [catalogue of building blocks](../best-practices/building-blocks.md) describes the same building blocks for the workflow engineer.

The [glossary](../glossary.md) explains the words.
