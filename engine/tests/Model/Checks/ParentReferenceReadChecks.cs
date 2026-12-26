using Elsa.Workflows.Engine.Actors;
using System.Data.Common;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>
/// The actor point and list reads show each listed actor's parent (#6906). These checks require their actual statements to reach
/// the actor's row by primary key: the table keeps every retired run for a while, so a scan grows with retained history.
/// </summary>
internal static class ParentReferenceReadChecks
{
    /// <summary>Verifies the exact parent of one child, and both read plans.</summary>
    internal static async Task VerifyAsync(bool postgres, EfStore probe, Observation plans, string tenant,
        string child, string parent, Action<bool, string> check, CancellationToken token)
    {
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
        // Only PostgreSQL and SQLite show their plans here.
        check(postgres && !ServerDatabase.IsPostgreSql || plans.Plans.Count >= 2 && plans.Plans.All(plan => SeeksInstancesByKey(postgres, plan)),
            $"the point and list reads seek Instances by primary key ({string.Join(" || ", plans.Plans.Select(plan => string.Join(" | ", plan)))})");
    }

    private static bool SeeksInstancesByKey(bool postgres, IReadOnlyList<string> plan) => postgres
        ? plan.Any(line => line.Contains("Scan using \"PK_elsa_engine_actor\" on elsa_engine_actor ", StringComparison.Ordinal)) &&
          !plan.Any(line => line.Contains("Seq Scan on elsa_engine_actor", StringComparison.Ordinal))
        : plan.Any(line => line.StartsWith("SEARCH ", StringComparison.Ordinal) && line.Contains("(Id=?)", StringComparison.Ordinal));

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
