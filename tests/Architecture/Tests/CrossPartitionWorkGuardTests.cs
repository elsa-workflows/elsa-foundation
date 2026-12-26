using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Elsa.Architecture.Tests;

/// <summary>
/// A key lock makes one transaction cover workflows of several partitions, which a store with several databases cannot keep. So every
/// method of the engine that takes one names its <c>CrossPartitionWork</c>, and that enum is the whole list of such work
/// (docs/architecture/storage-model.md, "Transactions across partitions"). The rule reads source text and follows the code when it
/// moves to another file or type.
/// </summary>
public sealed class CrossPartitionWorkGuardTests
{
    private const string Lock = "LockKeysAsync", Mark = "CrossesPartitions", List = "CrossPartitionWork";

    [Fact]
    public void Every_key_lock_of_the_engine_names_its_cross_partition_work()
    {
        var roots = Directory.EnumerateFiles(Path.Join(RepoPaths.RepoRoot, "engine", "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(RepoPaths.RepoRoot, file).Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin"))
            .Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: Path.GetRelativePath(RepoPaths.RepoRoot, file)).GetRoot())
            .ToArray();

        var findings = roots.SelectMany(Scan).ToArray();
        Assert.True(findings.Length == 0,
            "A key lock joins several partitions in one transaction. Name the work with [CrossesPartitions(CrossPartitionWork.…)] on the " +
            "method, and add a member to CrossPartitionWork only with a design decision:\n" + string.Join('\n', findings));

        var listed = roots.SelectMany(root => root.DescendantNodes().OfType<EnumDeclarationSyntax>())
            .Single(declaration => declaration.Identifier.Text == List).Members.Select(member => member.Identifier.Text);
        Assert.Equal(listed.Order(StringComparer.Ordinal), roots.SelectMany(Named).Distinct().Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Task M() => dialect.LockKeysAsync(db, keys, token);", 1)]
    [InlineData("Task M() => Run(async ct => { await store.Dialect.LockKeysAsync(db, keys, ct); });", 1)]
    [InlineData("[CrossesPartitions(CrossPartitionWork.ExclusiveStart)] Task M() => dialect.LockKeysAsync(db, keys, token);", 0)]
    [InlineData("[CrossesPartitions(CrossPartitionWork.ExclusiveStart)] Task M() => Run(async ct => { await store.Dialect.LockKeysAsync(db, keys, ct); });", 0)]
    [InlineData("[CrossesPartitions(CrossPartitionWork.ExclusiveStart)] Task M() => Task.CompletedTask;", 1)]
    [InlineData("internal abstract Task LockKeysAsync(EngineDb db, string[] keys, CancellationToken token);", 0)]
    public void The_rule_finds_unnamed_key_locks_and_names_without_a_key_lock(string member, int expected) =>
        Assert.Equal(expected, Scan(CSharpSyntaxTree.ParseText($"class C {{ {member} }}").GetRoot()).Count());

    private static IEnumerable<string> Scan(SyntaxNode root)
    {
        var locking = root.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(call => call.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: Lock })
            .Select(call => (Call: call, Method: call.FirstAncestorOrSelf<MethodDeclarationSyntax>())).ToArray();
        foreach (var (call, method) in locking)
            if (method is null || !Marks(method).Any())
                yield return $"{Where(call)}: a key lock without a name";
        foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
            if (Marks(method).Any() && locking.All(found => found.Method != method))
                yield return $"{Where(method)}: {method.Identifier.Text} names cross-partition work but takes no key lock";
    }

    private static IEnumerable<string> Named(SyntaxNode root) =>
        root.DescendantNodes().OfType<MethodDeclarationSyntax>().SelectMany(Marks)
            .Select(mark => mark.ArgumentList?.Arguments.FirstOrDefault()?.Expression)
            .OfType<MemberAccessExpressionSyntax>().Select(work => work.Name.Identifier.Text);

    private static IEnumerable<AttributeSyntax> Marks(MethodDeclarationSyntax method) =>
        method.AttributeLists.SelectMany(list => list.Attributes).Where(attribute => attribute.Name.ToString() == Mark);

    private static string Where(SyntaxNode node)
    {
        var position = node.GetLocation().GetLineSpan();
        return $"{position.Path.Replace('\\', '/')}:{position.StartLinePosition.Line + 1}";
    }
}
