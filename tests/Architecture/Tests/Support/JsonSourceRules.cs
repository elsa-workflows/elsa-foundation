using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Elsa.Architecture.Tests;

/// <summary>Finds JSON options that do not start from <c>JsonBaseline</c> and hashes of JSON that bypass <c>JsonHashInput</c>.</summary>
internal static class JsonSourceRules
{
    private static readonly HashSet<string> HashMethods = ["HashData", "TryHashData", "ComputeHash", "TryComputeHash", "AppendData"];
    private static readonly HashSet<string> JsonWriters = ["ToJsonString", "GetRawText"];

    public readonly record struct Finding(int Line, string Source);

    public static IEnumerable<Finding> Scan(SyntaxNode root) => root.DescendantNodes().Where(node => node switch
    {
        BaseObjectCreationExpressionSyntax creation => CreatesOptions(creation) && creation.ArgumentList is not { Arguments.Count: > 0 },
        MemberAccessExpressionSyntax { Expression: var owner, Name.Identifier.Text: var member } => Name(owner) switch
        {
            "JsonSerializerDefaults" => !InAttribute(node),
            "JsonSerializerOptions" => member is "Default" or "Web",
            _ => false
        },
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: var method } } call =>
            HashMethods.Contains(method) && call.ArgumentList.Arguments.Any(argument => IsJson(argument.Expression)),
        _ => false
    }).Select(node => new Finding(node.GetLocation().GetLineSpan().StartLinePosition.Line + 1, node.ToString()));

    private static bool CreatesOptions(BaseObjectCreationExpressionSyntax creation) => creation is ObjectCreationExpressionSyntax named
        ? IsOptions(named.Type)
        : creation.Parent switch
        {
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration } } => IsOptions(declaration.Type),
            EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property } => IsOptions(property.Type),
            ArrowExpressionClauseSyntax or ReturnStatementSyntax => ReturnType(creation) is { } type && IsOptions(type),
            _ => false
        };

    // The declared type of what the nearest enclosing member or function returns; a lambda declares none.
    private static TypeSyntax? ReturnType(SyntaxNode node) => node.Ancestors()
        .FirstOrDefault(ancestor => ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or MemberDeclarationSyntax) switch
        {
            LocalFunctionStatementSyntax function => function.ReturnType,
            MethodDeclarationSyntax method => method.ReturnType,
            BasePropertyDeclarationSyntax property => property.Type,
            _ => null
        };

    // The hashed bytes are JSON when the argument writes JSON, or names a local whose value does, directly or through other locals.
    private static bool IsJson(ExpressionSyntax argument)
    {
        var locals = argument.FirstAncestorOrSelf<MemberDeclarationSyntax>()?.DescendantNodes().OfType<VariableDeclaratorSyntax>()
            .Where(local => local.Initializer is not null).ToLookup(local => local.Identifier.Text);
        var seen = new HashSet<SyntaxNode>();
        var open = new Queue<SyntaxNode>([argument]);
        while (open.TryDequeue(out var value))
        {
            if (!seen.Add(value)) continue;
            if (WritesJson(value)) return true;
            foreach (var name in value.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
                foreach (var local in locals?[name.Identifier.Text].Where(local => InScope(local, name)) ?? [])
                    open.Enqueue(local.Initializer!);
        }

        return false;
    }

    private static bool InScope(VariableDeclaratorSyntax local, SyntaxNode use) =>
        local.FirstAncestorOrSelf<BlockSyntax>()?.Span.Contains(use.Span) != false;

    private static bool WritesJson(SyntaxNode node) => node.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>().Any(access =>
        JsonWriters.Contains(access.Name.Identifier.Text) ||
        Name(access.Expression) == "JsonSerializer" && access.Name.Identifier.Text.StartsWith("Serialize", StringComparison.Ordinal));

    // A source-generated context states its options in an attribute, which cannot name the baseline.
    private static bool InAttribute(SyntaxNode node) => node.FirstAncestorOrSelf<AttributeSyntax>() is not null;

    private static bool IsOptions(TypeSyntax type) => Name(type is NullableTypeSyntax nullable ? nullable.ElementType : type) == "JsonSerializerOptions";

    private static string? Name(ExpressionSyntax expression) => expression switch
    {
        SimpleNameSyntax simple => simple.Identifier.Text,
        QualifiedNameSyntax qualified => qualified.Right.Identifier.Text,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.Text,
        MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
        _ => null
    };
}
