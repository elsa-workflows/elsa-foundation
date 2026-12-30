using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using IActorType = Elsa.Actors.Core.IActorType;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Binds the workflow rows each actor declares before the store accepts a turn.</summary>
internal static class WorkflowContributionMappings
{
    internal static EfStore.OwnerBinding BindWorkerNode(this EfStore store, IActorType primary, IActorType? auxiliary)
    {
        var (main, other) = ActorAdapter.RequireRootActors(primary, auxiliary, WorkflowContributions.Supported);
        IActorType[] actors = auxiliary is null ? [primary] : [primary, auxiliary];
        var bindings = new ContributionBindings(actors,
            WorkflowMappers(primary.Type, main).Concat(WorkflowMappers(auxiliary?.Type, other)));
        return store.BindOwner(ActorAdapter.RootWithholding(primary, auxiliary), bindings);
    }

    private static IEnumerable<ContributionMapper> WorkflowMappers(string? actor, ContributionRules? declaration)
    {
        if (actor is null || declaration is null) yield break;
        if (declaration.Accepts<ActorValueRecord>())
            yield return ContributionMapper.For<ActorValueRecord, RecordedValueEntity>(actor, declaration, new RecordedValueMapper());
        if (declaration.Accepts<WorkflowOutputProjection>())
            yield return ContributionMapper.For<WorkflowOutputProjection, TerminalOutputEntity>(actor, declaration, new WorkflowOutputMapper());
    }

    private sealed class RecordedValueMapper : IActorContributionMapper<ActorValueRecord>
    {
        public void Map(ActorValueRecord value, ActorContributionContext context, IActorRowStager rows) =>
            rows.Stage(new RecordedValueEntity
            {
                Tenant = context.Tenant, Reference = context.Reference, Revision = context.Revision, Ordinal = context.Ordinal,
                Kind = (int)value.Kind, Key = value.Key, ActivityExecution = value.ActivityExecution, RecordedAt = context.RecordedAt,
                Status = (int)value.Status, Size = value.Size,
                ExpiresAt = value is { Payload: not null, RetentionMilliseconds: { } retention } ? checked(context.RecordedAt + retention) : null,
                Payload = value.Payload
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
