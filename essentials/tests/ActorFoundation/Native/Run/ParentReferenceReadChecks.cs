using Kernel.Foundation.Hosting;
using System.Data.Common;
using System.Runtime.CompilerServices;
using Kernel.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Kernel.Native.Run;

/// <summary>
/// The actor point and list reads project each listed actor's parent reference (#6906). These checks hold that projection
/// to the earlier lookup by FoundationReference for every listed actor, and require the reads' actual statements to reach
/// the actor's Instances row by primary key: Instances keeps every retired run, so a scan grows with retained history.
/// </summary>
internal static class ParentReferenceReadChecks
{
    // The projection before #6906. It matched Instances by FoundationReference, which has no index.
    private const string ScanningProjection = """
        (SELECT p."Reference" FROM "Instances" child JOIN "FoundationRootBirths" p
            ON p."Actor" = child."Parent" AND p."Tenant" = child."FoundationTenant" AND p."Creation" = 1
            WHERE child."FoundationReference" = l."Reference" AND child."FoundationTenant" = l."Tenant")
        """;

    internal sealed record Equivalence(long Rows, long WithParent, long Differing);

    /// <summary>Verifies equivalence over the current actor list, the exact parent of one child, and both read plans.</summary>
    internal static async Task VerifyAsync(bool postgres, KernelDb db, EfStore probe, Observation plans, string tenant,
        string child, string parent, Action<bool, string> check, CancellationToken token)
    {
        await VerifyEquivalenceAsync(postgres, db, check, token);
        plans.Clear();
        var point = await probe.ReadRootActorAsync(tenant, child, token);
        // The tenant can list more actors than one page holds, so page on until the child is found.
        RootListItem? listed = null;
        for (var after = default(ActorListBookmark); listed is null;)
        {
            var page = await probe.ReadRootActorListAsync(tenant, new(), after, 1000, token);
            listed = page.Items.FirstOrDefault(item => item.Reference == child);
            if (page.Items.Count == 0) break;
            after = new(0, page.Items[^1].Reference);
        }
        check(point?.Item.ParentReference == parent && listed?.ParentReference == parent,
            "the point and list reads project the child's exact parent reference");
        check(plans.Plans.Count >= 2 && plans.Plans.All(plan => SeeksInstancesByKey(postgres, plan)),
            $"the point and list reads seek Instances by primary key ({string.Join(" || ", plans.Plans.Select(plan => string.Join(" | ", plan)))})");
    }

    /// <summary>Requires the current projection to return the earlier lookup's parent for every listed actor.</summary>
    internal static async Task VerifyEquivalenceAsync(bool postgres, KernelDb db, Action<bool, string> check, CancellationToken token)
    {
        var compared = await db.Database.SqlQuery<Equivalence>(EfStore.WithRootParent(FormattableStringFactory.Create($"""
            SELECT CAST(count(*) AS bigint) AS "Rows",
                CAST(coalesce(sum(CASE WHEN x.scanned IS NOT NULL THEN 1 ELSE 0 END), 0) AS bigint) AS "WithParent",
                CAST(coalesce(sum(CASE WHEN x.scanned IS NULL AND x.seeked IS NULL OR x.scanned = x.seeked THEN 0 ELSE 1 END), 0) AS bigint) AS "Differing"
            FROM (SELECT {ScanningProjection} AS scanned, /*parent*/ AS seeked FROM "FoundationActorList" l) x
            """), postgres)).SingleAsync(token);
        check(compared is { Rows: > 1, WithParent: > 0, Differing: 0 },
            $"the primary-key parent lookup matches the FoundationReference lookup for every listed actor ({compared})");
    }

    private static bool SeeksInstancesByKey(bool postgres, IReadOnlyList<string> plan) => postgres
        ? plan.Any(line => line.Contains("Scan using \"PK_Instances\" on \"Instances\" child", StringComparison.Ordinal)) &&
          !plan.Any(line => line.Contains("Seq Scan on \"Instances\"", StringComparison.Ordinal))
        : plan.Any(line => line.StartsWith("SEARCH child USING", StringComparison.Ordinal) && line.Contains("(Id=?)", StringComparison.Ordinal)) &&
          !plan.Any(line => line.StartsWith("SCAN child", StringComparison.Ordinal));

    /// <summary>Records the plan of each statement that projects a parent reference, as it runs, on its own connection.</summary>
    internal sealed class Observation(bool postgres) : DbCommandInterceptor
    {
        private readonly List<IReadOnlyList<string>> plans = [];

        internal IReadOnlyList<IReadOnlyList<string>> Plans
        {
            get { lock (plans) return [.. plans]; }
        }

        internal void Clear()
        {
            lock (plans) plans.Clear();
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.Contains("AS \"ParentReference\"", StringComparison.Ordinal)) return result;
            var plan = postgres
                ? await ExplainPostgresAsync((NpgsqlCommand)command, cancellationToken)
                : await ExplainSqliteAsync(command, cancellationToken);
            lock (plans) plans.Add(plan);
            return result;
        }

        // A fixture this small lets PostgreSQL prefer a scan over any index. With scans disabled, the plan still scans only
        // when no index path exists, which is the regression this check catches.
        private static async Task<IReadOnlyList<string>> ExplainPostgresAsync(NpgsqlCommand command, CancellationToken token)
        {
            var connection = command.Connection!;
            await using (var off = new NpgsqlCommand("SET enable_seqscan = off", connection, command.Transaction))
                await off.ExecuteNonQueryAsync(token);
            try
            {
                await using var explain = command.Clone();
                explain.CommandText = "EXPLAIN (COSTS OFF) " + command.CommandText;
                var lines = new List<string>();
                await using var reader = await explain.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token)) lines.Add(reader.GetString(0));
                return lines;
            }
            finally
            {
                await using var reset = new NpgsqlCommand("RESET enable_seqscan", connection, command.Transaction);
                await reset.ExecuteNonQueryAsync(token);
            }
        }

        private static async Task<IReadOnlyList<string>> ExplainSqliteAsync(DbCommand command, CancellationToken token)
        {
            await using var explain = command.Connection!.CreateCommand();
            explain.Transaction = command.Transaction;
            explain.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
            foreach (DbParameter parameter in command.Parameters)
            {
                var copy = explain.CreateParameter();
                copy.ParameterName = parameter.ParameterName;
                copy.DbType = parameter.DbType;
                copy.Value = parameter.Value;
                explain.Parameters.Add(copy);
            }
            var lines = new List<string>();
            await using var reader = await explain.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) lines.Add(reader.GetString(3));
            return lines;
        }
    }
}
