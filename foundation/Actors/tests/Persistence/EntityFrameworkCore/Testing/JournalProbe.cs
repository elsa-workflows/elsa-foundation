using Elsa.Actors.Core;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

public static class JournalProbe
{
    public readonly record struct Append(int Partition, long Position, ActorJournalRow Row);

    public static (IReadOnlyList<object?[]> Entries, IReadOnlyList<object?[]> Gaps) Stage(
        JournalProjection projection, IEnumerable<Append> appends) =>
        projection.Stage(appends.Select(item => new JournalAppend(item.Partition, item.Position, item.Row)));
}
