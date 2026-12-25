using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;
using static Elsa.Architecture.Tests.RepoPaths;

namespace Elsa.Architecture.Tests;

/// <summary>
/// The lineage statements that read a member and insert its children are called only through <c>RootScheduleLineage</c> (#6928),
/// because it refuses a member of another tenant and children of a deleted parent.
/// </summary>
public sealed class ScheduleLineageCallSiteGuardTests
{
    private static readonly string Owner = Path.Combine("essentials", "src", "ActorFoundation", "BuiltIn", "Store", "EntityFrameworkCore",
        "RootScheduleLineage.cs");

    private static readonly HashSet<string> LineageStatements =
        ["ReadLineageMemberAsync", "InsertLineageChildrenAsync"];

    [Fact]
    public void Only_RootScheduleLineage_calls_the_lineage_statements()
    {
        var calls = Directory.EnumerateFiles(Path.Combine(RepoRoot, "essentials", "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .SelectMany(path =>
            {
                var file = Path.GetRelativePath(RepoRoot, path);
                return LineageCalls(File.ReadAllText(path)).Select(call => (File: file, Site: $"{file}:{call.Line} {call.Name}"));
            })
            .ToArray();

        // The owner's own calls prove the scan reached the source: one per statement.
        Assert.Equal(2, calls.Count(call => call.File == Owner));
        var bypasses = calls.Where(call => call.File != Owner).Select(call => call.Site).ToArray();
        Assert.True(bypasses.Length == 0,
            "Call the schedule lineage through RootScheduleLineage, which refuses a member of another tenant:" +
            Environment.NewLine + string.Join(Environment.NewLine, bypasses));
    }

    // Each call form the scan must see (#6939). The null-conditional and unqualified generic forms were missed before.
    [Theory]
    [InlineData("s.ReadLineageMemberAsync(db, r, t);")]
    [InlineData("ReadLineageMemberAsync(db, r, t);")]
    [InlineData("s?.ReadLineageMemberAsync(db, r, t);")]
    [InlineData("ReadLineageMemberAsync<int>(db, r, t);")]
    [InlineData("s.ReadLineageMemberAsync<int>(db, r, t);")]
    [InlineData("s?.ReadLineageMemberAsync<int>(db, r, t);")]
    public void The_scan_sees_every_call_form(string statement)
    {
        var calls = LineageCalls($"class C {{ void M() {{ {statement} }} }}");

        Assert.Equal(("ReadLineageMemberAsync", 1), Assert.Single(calls));
    }

    /// <summary>Lineage statement calls in one source file, from its syntax tree, so comments, strings and line breaks
    /// neither hide a call nor invent one.</summary>
    private static IEnumerable<(string Name, int Line)> LineageCalls(string source) =>
        CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Select(call => (Call: call, Name: (call.Expression switch
            {
                MemberAccessExpressionSyntax member => member.Name,
                MemberBindingExpressionSyntax binding => binding.Name,
                SimpleNameSyntax name => name,
                _ => null
            })?.Identifier.ValueText))
            .Where(call => call.Name is not null && LineageStatements.Contains(call.Name))
            .Select(call => (call.Name!, call.Call.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
}
