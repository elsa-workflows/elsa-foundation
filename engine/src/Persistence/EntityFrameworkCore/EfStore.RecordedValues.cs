using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    private bool SupportsContributions(TurnCommit turn, TurnContributions contributions) =>
        contributions.Matches(turn) && _owner?.Contributions?.Supports(contributions) == true;

    private static QualifiedRootCheckpoint WithContributions(QualifiedRootCheckpoint checkpoint, TurnContributions? contributions) =>
        contributions is null ? checkpoint : checkpoint switch
        {
            FirstRootCheckpoint first => first with { Contributions = contributions },
            RootTurnCheckpoint next => next with { Contributions = contributions },
            _ => throw RootShape()
        };

    private static IEnumerable<ContributionMapper> WorkflowMappers(string? actor, ContributionRules? declaration)
    {
        if (actor is null || declaration is null) yield break;
        if (declaration.Accepts<ActorValueRecord>())
            yield return ContributionMapper.For<ActorValueRecord, RecordedValueEntity>(actor, declaration, new RecordedValueMapper());
        if (declaration.Accepts<WorkflowOutputProjection>())
            yield return ContributionMapper.For<WorkflowOutputProjection, TerminalOutputEntity>(actor, declaration, new WorkflowOutputMapper());
    }

    internal static void StageContributions(EngineDb db, EngineDbContext engine, TurnContributions? contributions,
        string tenant, string reference, long revision)
    {
        if (contributions is null) return;
        var bindings = db.Contributions ?? throw RootShape();
        bindings.Stage(contributions, tenant, reference, revision, db.FencedAt, row => engine.Add(row));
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
}
