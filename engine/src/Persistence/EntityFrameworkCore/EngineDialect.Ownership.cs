using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>What each database writes in its own way to keep who owns which partition, and what its errors mean.</summary>
internal abstract partial class EngineDialect
{
    /// <summary>Whether several hosts can use the database at the same time.</summary>
    internal virtual bool IsServer => true;

    /// <summary>The statements of a commit.</summary>
    internal abstract CommitDialect Commit { get; }

    /// <summary>The expression for the time of the database, in Unix milliseconds.</summary>
    internal string Clock => Commit.Now;

    /// <summary>What an error of the database says about the transaction that it ended. It is null for an error from elsewhere.</summary>
    internal abstract Failure? Classify(Exception error);

    /// <summary>
    /// Whether the driver can go on waiting for the database after its caller has cancelled. The store then ends the session
    /// (<see cref="MySqlSessionAbort"/>).
    /// </summary>
    internal virtual bool IgnoresCancellation => false;

    /// <summary>The statement that limits how long the statements of a transaction wait for a row that others hold.</summary>
    internal virtual string? LimitLockWait(TimeSpan limit) => null;

    /// <summary>The statement that undoes <see cref="LimitLockWait"/>, on a database whose sessions would keep the limit.</summary>
    internal virtual string? ResetLockWait => null;

    /// <summary>The statement that limits how long each later statement of a transaction can run.</summary>
    internal virtual string? LimitStatementTime(TimeSpan limit) => null;

    /// <summary>
    /// Writes that <paramref name="node"/> is there. With <paramref name="lease"/> it also keeps its partitions for that long.
    /// </summary>
    /// <returns>The time of the database, in Unix milliseconds.</returns>
    internal async Task<long> BeatAsync(EngineDb db, string node, TimeSpan? lease, CancellationToken token) =>
        (await db.Database.SqlQueryRaw<long>(Sql(Beat(lease is { } length ? (long)length.TotalMilliseconds : null)), NodeAdvertisement.Arguments(node))
            .ToListAsync(token))[0];

    /// <summary>
    /// The statement of <see cref="BeatAsync"/>, with {0} for the node and the <see cref="NodeAdvertisement"/> after it. It reads the time once.
    /// </summary>
    // SQLite needs the WHERE, because it would read ON CONFLICT as the condition of a join.
    protected virtual string Beat(long? lease) => $"""
        INSERT INTO "elsa_engine_node" ("Id", "SeenAt", "LeaseUntil", {NodeAdvertisement.Columns})
        SELECT {"{0}"}, clock.now, {LeaseUntil("clock.now", lease)}, {NodeAdvertisement.Parameters} FROM (SELECT {Clock} AS now) clock WHERE true
        ON CONFLICT ("Id") DO UPDATE SET "SeenAt" = excluded."SeenAt",{(lease is null ? "" : """ "LeaseUntil" = excluded."LeaseUntil",""")} {NodeAdvertisement.Update}
        RETURNING "SeenAt" AS "Value"
        """;

    protected static string LeaseUntil(string now, long? lease) => lease is null ? "0" : FormattableString.Invariant($"{now} + {lease}");

    /// <summary>
    /// Changes the partitions <paramref name="ids"/> that <paramref name="where"/> finds. The transaction locks them in ascending order.
    /// </summary>
    /// <param name="ids">The partitions in ascending order, separated by commas.</param>
    internal virtual string UpdatePartitions(string ids, string set, string where) =>
        $"""UPDATE "elsa_engine_partition" SET {set} WHERE "Id" IN ({ids}) AND ({where})""";

    /// <summary>The same for partitions that node {0} has afterwards. The statement returns them as <see cref="TakenPartition"/>.</summary>
    internal virtual string TakePartitions(string ids, string set, string where) => $"""
        {UpdatePartitions(ids, set, where)}
        RETURNING "elsa_engine_partition"."Id", "Epoch", "Position", {Clock} AS "Now", "Died"
        """;

    internal sealed record TakenPartition(int Id, long Epoch, long Position, long Now, bool Died);

    /// <summary>Whether the last owner of a partition was another node than {0}, as a value that a column can get.</summary>
    internal virtual string HadOtherOwner => """("Owner" IS NOT NULL AND "Owner" <> {0})""";

    /// <summary>Whether the columns <paramref name="first"/> and <paramref name="second"/> are one of <paramref name="pairs"/>.</summary>
    internal virtual string IsOneOf(string first, string second, IEnumerable<(int First, long Second)> pairs) =>
        string.Join(" OR ", pairs.Select(pair => FormattableString.Invariant($"({first} = {pair.First} AND {second} = {pair.Second})")));
}
