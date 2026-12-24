using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal static Task InstallFirstRootCheckpointsAsync(KernelDb db, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlRawAsync(PostgresFirstRootColumns, cancellationToken);

    internal const string PostgresFirstRootColumns = """
        ALTER TABLE "Instances" ADD COLUMN IF NOT EXISTS "FoundationReference" text COLLATE "C" REFERENCES "FoundationRootBirths" ("Reference"),
                              ADD COLUMN IF NOT EXISTS "FoundationTenant" text COLLATE "C",
                              ADD COLUMN IF NOT EXISTS "FoundationHeader" text,
                              ADD COLUMN IF NOT EXISTS "FoundationWriteRevision" bigint,
                              ADD COLUMN IF NOT EXISTS "FoundationTerminalRevision" bigint,
                              ADD COLUMN IF NOT EXISTS "FoundationTerminalAt" bigint;
        """;

    private static string IsRecordedJobResult(string prefix = "") =>
        $"""{prefix}"InboxScope" = {RootTimedJobScope} AND {prefix}"Kind" = '{Kinds.JobFinished}'""";

    private static readonly string RecordedJobResultIndex = $"""
        ("Partition", "Target", "JobGeneration") WHERE {IsRecordedJobResult()}
        """;

    internal static string RenderSqliteOutcomePrefixes(string sql) => PostgresOutcomePrefix.Replace(sql,
        static match => $"{match.Groups["column"].Value}{match.Groups["negation"].Value} GLOB '{{{match.Groups["prefix"].Value}*'");

    // Only literal outcome prefixes appear in the shared predicates. GLOB keeps their PostgreSQL case sensitivity.
    private static readonly Regex PostgresOutcomePrefix = new(
        """(?<column>(?:[A-Za-z_][A-Za-z0-9_]*\.)?"Entries")(?<negation> NOT)? LIKE '\{\{(?<prefix>[^'%]*)%'""", RegexOptions.CultureInvariant);
}
