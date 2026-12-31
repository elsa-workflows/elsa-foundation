# Elsa.Actors.Persistence.Schema.EntityFrameworkCore

`ActorMappings.Apply` adds the actor tables to an EF Core model, including partitions, inboxes,
actor state, journal entries and receipts. The workflow host's `EngineDbContext` applies these
mappings alongside `WorkflowMappings` in one model. Hosts that call `ActorMappings` opt in to the
experimental storage contract (`ELSAEXP001` in 4.0).

The engine's `Engine` EF module owns the provider migrations, migration history and store version
for that model. Apply migrations through the host's Prepare phase. There is no separate actor migration
step for this deployment. See [ADR 0105](https://github.com/elsa-workflows/elsa-foundation/blob/main/docs/adr/0105-actor-foundation-is-independent-of-the-workflow-engine.md).
