using Elsa.Actors.Core;
using Elsa.Actors.Persistence.EntityFrameworkCore;
using Elsa.Actors.Durable;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Binds the workflow rows each actor declares before the store accepts a turn.</summary>
internal static class WorkflowContributionMappings
{
    internal static readonly ContributionMapping[] Mappings =
    [
        ContributionMapping.For<ActorValueRecord, RecordedValueEntity>(WorkflowContributions.Value, new RecordedValueMapper()),
        ContributionMapping.For<WorkflowOutputProjection, TerminalOutputEntity>(WorkflowContributions.Output, new WorkflowOutputMapper())
    ];

    private sealed class RecordedValueMapper : IActorContributionMapper<ActorValueRecord>
    {
        public void Map(ActorValueRecord value, ActorContributionContext context, IActorRowStager rows) =>
            rows.Stage(new RecordedValueEntity
            {
                Tenant = context.Tenant, Reference = context.Reference, Revision = context.Revision, Ordinal = context.Ordinal,
                Kind = (int)value.Kind, Key = value.Key, ActivityExecution = value.ActivityExecution, RecordedAt = context.RecordedAt,
                Status = (int)value.Status, Size = value.Size,
                ExpiresAt = value is { Payload: not null, RetentionMilliseconds: { } retention } ? checked(context.RecordedAt + retention) : null,
                Payload = CompressedContent.Compress(value.Payload)
            });
    }

    private sealed class WorkflowOutputMapper : IActorContributionMapper<WorkflowOutputProjection>
    {
        public void Map(WorkflowOutputProjection output, ActorContributionContext context, IActorRowStager rows) =>
            rows.Stage(new TerminalOutputEntity
            {
                Tenant = context.Tenant, Reference = context.Reference, Revision = context.Revision, CapturedAt = context.RecordedAt,
                Names = output.Names, Output = output.Value
            });
    }
}
