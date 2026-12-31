# Persistence core

Provider-neutral persistence-scope primitives and source revision contracts.

## Persistence scope

`PersistenceScope`, `PersistenceAccessContext`, `PersistenceAccessPolicy` and `PersistenceAccessPurpose`
(`Elsa.Persistence.Core.Models`), the accessor, binder, scope source, scope runner and operation-scope factory contracts
(`Elsa.Persistence.Core.Contracts`), and `AddPersistenceCore` with its default single-scope registrations
(`Elsa.Persistence.Core.Extensions`) form the shared persistence-scope vocabulary of
[ADR 0097](../../../../docs/adr/0097-elsa-4-multi-tenancy-contract-level-scope.md). They moved here from
`Elsa.Workflows.Runtime.Core` (#4136) so that Identity, Design and other domains reach them without a Runtime reference.
A persistence scope is a storage partition, not a source revision `SourceScope`.

## PostgreSQL connections without a password

A host whose PostgreSQL password is a short-lived token registers an `IPostgreSqlDataSources`
(`Elsa.Persistence.Core.PostgreSql`), as an instance on its own container so that all shells share its connection pools. EF
contexts, the workflow engine and the database locks then take their connections from it, and keep their connection string:
that string decides which stores can share a transaction. `Elsa.Persistence.AzureIdentity` is the implementation for
[Azure](../../../../docs/azure-database-identity.md).

## Source revision contracts

Provider-neutral working-copy, snapshot and retained-reference contracts shared by typed authoring
adapters. A source concurrency revision is not a release version; a snapshot is not executable material.
The scope is trusted adapter context, never authored JSON. Domain adapters retain permissions,
serialization profiles, validation and editing/cardinality policy.

The EF implementation and consumer-owned context composition are documented in
[Persistence.EntityFrameworkCore](../EntityFrameworkCore/EXTENSION_POINTS.md#shared-source-revisions).
Workflow and Agent placement, publication successor and pre-GA reset boundaries live in
[spec 1179](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/1179-agents/plan.md#3790-source-slice-placement-and-transition).
