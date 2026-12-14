using System.Text.RegularExpressions;
using Xunit;
using static Elsa.Architecture.Tests.RepoPaths;

namespace Elsa.Architecture.Tests;

/// <summary>
/// The three lineage statements that bind the owned commit source (read, child insert, retirement) are called only
/// through <c>RootScheduleLineage</c> (#6928).
/// <para>
/// <c>RootScheduleLineage</c> refuses a SQLite store outside the shipped root runtime before any command. The SQLite statement
/// set itself binds its commit source as ready, so a caller that reached it directly would read and write the lineage of a
/// store that has no runtime to prove it. The runner's <c>sqlite-root-retirement</c> check covers the refusal on both
/// lineage writers; this guard covers a new caller that would skip them.
/// </para>
/// </summary>
public sealed class ScheduleLineageCallSiteGuardTests
{
    private static readonly string Owner = Path.Combine("essentials", "src", "ActorFoundation", "BuiltIn", "Store", "EntityFrameworkCore",
        "RootScheduleLineage.cs");

    private static readonly Regex LineageStatementCall = new(
        @"\.\s*(ReadLineageMemberAsync|InsertLineageChildrenAsync|RetireLineageMemberAsync)\s*\(", RegexOptions.Compiled);

    [Fact]
    public void Only_RootScheduleLineage_calls_the_lineage_statements()
    {
        var calls = Directory.EnumerateFiles(Path.Combine(RepoRoot, "essentials", "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .SelectMany(path => File.ReadLines(path).Select((line, index) => (path, line, index)))
            .Where(item => !item.line.TrimStart().StartsWith("//", StringComparison.Ordinal))
            .SelectMany(item => LineageStatementCall.Matches(item.line)
                .Select(match => (File: Path.GetRelativePath(RepoRoot, item.path),
                    Site: $"{Path.GetRelativePath(RepoRoot, item.path)}:{item.index + 1} {match.Groups[1].Value}")))
            .ToArray();

        // The owner's own calls prove the scan reached the source: one per statement.
        Assert.Equal(3, calls.Count(call => call.File == Owner));
        var bypasses = calls.Where(call => call.File != Owner).Select(call => call.Site).ToArray();
        Assert.True(bypasses.Length == 0,
            "Call the schedule lineage through RootScheduleLineage, which refuses a SQLite store outside the shipped root runtime:" +
            Environment.NewLine + string.Join(Environment.NewLine, bypasses));
    }
}
