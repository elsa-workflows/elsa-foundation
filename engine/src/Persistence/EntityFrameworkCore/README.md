# Elsa.Workflows.Engine.Persistence.EntityFrameworkCore

The workflow engine adds admission policy, projections, reads and cleanup to the
[relational actor store](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Persistence/EntityFrameworkCore/README.md).
Both use the same EF Core model and transaction for a checkpoint. See [ADR 0105](https://github.com/elsa-workflows/elsa-foundation/blob/main/docs/adr/0105-actor-foundation-is-independent-of-the-workflow-engine.md).

## Run history rows

The writer that appends a journal row numbers its entries (`FirstSequence` to `LastSequence`) and writes its history rows in
the same transaction: its first structural outcomes in `elsa_engine_playback_activity`, the first malformed entry in
`elsa_engine_playback_gap`, and the scope memberships in `elsa_engine_playback_scope`. The provider assigns positions before projection. The schema has no triggers. History is readable as soon as the run's commit lands. The owned
commit is the only writer.

A scope row says that an activity is inside a composite activity, at any depth. The composite activity itself has no row: it
is always the first of its scope. The scope `''` lists the activities whose path to the root is unknown.

The database guards Playback and scope rows that are unique per activity, ordinal and sequence. Gap-free numbers per actor, a
history for every journal row, the classification rules, and the removal of every history row with its run are the writer's.

The check `playback-writer-parity <sqlite|server>` writes an edge-case corpus through real commits and compares the stored
rows with one expected result for both engines.

## Workflow reads

`ReadStore` extends `ActorProjectionReader` and reads workflows for hosts and operators, each time from one snapshot.
`RootReads` delegates actor paging, cursor and tenant checks to `ActorReads`. The engine's `RecordedValues`
holds the rules for the values that workflows recorded.
A payload read holds the exact value until its audit commits. Erasure and expiry keep the record without its payload.

## Search and cleanup

`WorkflowSearchKeys` computes the definition and correlation indexes from the original labels. The actor list checks
the exact label on every candidate. A matching index key alone cannot select a run.

Operator deletion and retention use the same retirement transaction. `EngineDb.DeleteJournalProjectionAsync`
removes playback rows, scopes and gaps before journal deletion. `WorkflowProjectionCleanup` removes
terminal outputs, recorded values and their audit rows by tenant and reference.
`ScheduleLineage` stages new children with their births and marks each member retired with its run.
The final sweep checks for live descendants of the same tenant and for schedule roots in its existing page query.
Only then can `WorkflowProjectionCleanup` remove the retained response and lineage alongside the expired actor.
The provider owns the retirement mark, list removal, receipts and commit.

## Cross-domain contributions

`ServerRootIngress` implements [`IIngress`](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Core/EXTENSION_POINTS.md#actor-ingress)
from `Elsa.Actors.Core`. It takes the tenant from the scope supplied by the host.

`WorkflowJournalProjector` implements `IActorJournalProjector` from [Elsa.Actors.Core](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Core/EXTENSION_POINTS.md#provider-mappings).
It stages the first outcome for each activity and the first malformed slot in each append.
`WorkflowJournalMapping` binds the projector and the playback row mappings. The actor provider supplies the
partition and position and writes the candidates, their scopes and the gap marks as sets in the owned commit.
The projector has no database handle.

`WorkflowContributionMappings.RecordedValueMapper` implements `IActorContributionMapper<ActorValueRecord>` from [Elsa.Actors.Core](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Core/EXTENSION_POINTS.md#provider-mappings).
`WorkflowContributionMappings.WorkflowOutputMapper` implements `IActorContributionMapper<WorkflowOutputProjection>` for named terminal output.
`ActorOwners` binds the host's mappings for each actor's declared types. Worker turns and inline promotion stage
their rows in the actor checkpoint's EF context. Only the provider can save or commit.
