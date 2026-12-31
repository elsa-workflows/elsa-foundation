using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    private bool SupportsContributions(TurnCommit turn, TurnContributions contributions) =>
        contributions.Matches(turn) && _owner?.Contributions?.Supports(contributions) == true;

    private static QualifiedRootCheckpoint WithContributions(QualifiedRootCheckpoint checkpoint, TurnContributions? contributions) =>
        contributions is null ? checkpoint : checkpoint switch
        {
            FirstRootCheckpoint first => first with { Contributions = contributions },
            InlineRootCheckpoint start => start with { First = start.First with { Contributions = contributions } },
            RootTurnCheckpoint next => next with { Contributions = contributions },
            _ => throw new RootShapeRefusal()
        };

    internal static void StageContributions(ActorDb db, DbContext engine, TurnContributions? contributions,
        string tenant, string reference, long revision)
    {
        if (contributions is null) return;
        var bindings = db.Contributions ?? throw new RootShapeRefusal();
        bindings.Stage(contributions, tenant, reference, revision, db.FencedAt, row => engine.Add(row));
    }
}
