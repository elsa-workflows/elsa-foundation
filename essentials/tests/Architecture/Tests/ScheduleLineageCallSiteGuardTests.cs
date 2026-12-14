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

    // Comments are blanked to spaces, keeping line breaks, so a call spelled across lines still matches and keeps its line.
    private static readonly Regex Comment = new(@"//[^\n]*|/\*.*?\*/", RegexOptions.Compiled | RegexOptions.Singleline);

    [Fact]
    public void Only_RootScheduleLineage_calls_the_lineage_statements()
    {
        var calls = Directory.EnumerateFiles(Path.Combine(RepoRoot, "essentials", "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .SelectMany(path =>
            {
                var source = WithoutComments(File.ReadAllText(path));
                var file = Path.GetRelativePath(RepoRoot, path);
                return LineageStatementCall.Matches(source).Select(match => (File: file,
                    Site: $"{file}:{source.AsSpan(0, match.Index).Count('\n') + 1} {match.Groups[1].Value}"));
            })
            .ToArray();

        // The owner's own calls prove the scan reached the source: one per statement.
        Assert.Equal(3, calls.Count(call => call.File == Owner));
        var bypasses = calls.Where(call => call.File != Owner).Select(call => call.Site).ToArray();
        Assert.True(bypasses.Length == 0,
            "Call the schedule lineage through RootScheduleLineage, which refuses a SQLite store outside the shipped root runtime:" +
            Environment.NewLine + string.Join(Environment.NewLine, bypasses));
    }

    private static string WithoutComments(string source) =>
        Comment.Replace(source, match => new string([.. match.Value.Select(c => c == '\n' ? '\n' : ' ')]));
}
