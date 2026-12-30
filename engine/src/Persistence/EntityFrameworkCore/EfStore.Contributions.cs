using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;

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

    internal static void StageContributions(EngineDb db, EngineDbContext engine, TurnContributions? contributions,
        string tenant, string reference, long revision)
    {
        if (contributions is null) return;
        var bindings = db.Contributions ?? throw RootShape();
        bindings.Stage(contributions, tenant, reference, revision, db.FencedAt, row => engine.Add(row));
    }
}
