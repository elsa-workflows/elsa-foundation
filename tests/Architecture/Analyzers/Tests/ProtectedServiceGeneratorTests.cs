using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Elsa.Architecture.Analyzers.Tests;

public sealed class ProtectedServiceGeneratorTests
{
    private const string Preamble = """
        #nullable enable
        global using System;
        global using System.Threading;
        global using System.Threading.Tasks;
        global using Elsa.Foundation.Identity.Core.Authorization;
        namespace Other
        {
            public sealed class RequiresPermissionAttribute(string permission) : Attribute;
        }
        namespace Example
        {
            internal interface IImplementation
            {
                Task ReadAsync(CancellationToken cancellationToken);
                Task<string?>? InvalidLookupAsync(CancellationToken cancellationToken);
                Task<string?> FindAsync(string key, CancellationToken cancellationToken);
                Task WriteAsync(string value, CancellationToken cancellationToken);
                Task SaveAsync(string? value, CancellationToken cancellationToken);
                Task UpdateAsync(int @event, string? value, CancellationToken cancellationToken);
            }

            internal sealed class KeyLookupPolicy
            {
                public Task<OperationAuthorization> AuthorizeAsync(string permission, string key, CancellationToken cancellationToken) =>
                    Task.FromResult(OperationAuthorization.Forbidden);
            }

            internal sealed class Policy
            {
                public Task<OperationAuthorization> AuthorizeAsync(string permission, int @event, string? value, CancellationToken cancellationToken) =>
                    Task.FromResult(OperationAuthorization.Forbidden);

                public Task<OperationAuthorization> AuthorizeAsync(string permission, string value, CancellationToken cancellationToken) =>
                    Task.FromResult(OperationAuthorization.Forbidden);
            }
        }
        """;

    [Theory]
    [InlineData("")]
    [InlineData("[GenerateTry]")]
    [InlineData("[Other.RequiresPermission(\"read\")]")]
    [InlineData("[RequiresPermission(\"  \")]")]
    [InlineData("[RequiresPermission(null)]")]
    [InlineData("[RequiresPermission(\"read\"), AllowAnonymousOperation]")]
    public void One_invalid_operation_rejects_the_entire_contract(string declaration)
    {
        var result = Generate($$"""
            namespace Example;
            [ProtectedService(typeof(IImplementation), typeof(Policy))]
            public partial interface IExample
            {
                [RequiresPermission("write")] Task WriteAsync(string value, CancellationToken cancellationToken);
            }
            public partial interface IExample
            {
                {{declaration}} Task ReadAsync(CancellationToken cancellationToken);
            }
            """, out _);
        AssertRejected(result, "ELSAAUTH001");
    }

    [Theory]
    [InlineData("interface IExample { [AllowAnonymousOperation] Task ReadAsync(CancellationToken cancellationToken); }")]
    [InlineData("partial interface IExample : IImplementation { }")]
    [InlineData("partial interface IExample<T> { [AllowAnonymousOperation] Task ReadAsync(CancellationToken cancellationToken); }")]
    [InlineData("partial interface IExample { string Name { get; } }")]
    [InlineData("partial interface IExample { [AllowAnonymousOperation] Task WriteAsync(dynamic value, CancellationToken token); }")]
    [InlineData("partial interface IExample { [AllowAnonymousOperation] Task WriteAsync(string? value = \"other\", CancellationToken token = default); }")]
    [InlineData("partial interface IExample { [AllowAnonymousOperation] Task ReadAsync(); }")]
    [InlineData("partial interface IExample { [AllowAnonymousOperation] Task ReadAsync(CancellationToken cancellationToken) => Task.CompletedTask; }")]
    [InlineData("partial interface IExample { [AllowAnonymousOperation] ValueTask ReadAsync(CancellationToken cancellationToken); }")]
    [InlineData("partial interface IExample { [AllowAnonymousOperation] Task<string?>? InvalidLookupAsync(CancellationToken cancellationToken); }")]
    [InlineData("partial interface IExample { [AllowAnonymousOperation] Task ReadAsync(CancellationToken first, CancellationToken second); }")]
    [InlineData("partial interface IExample { [AllowAnonymousOperation] Task ReadAsync(CancellationToken cancellationToken); [AllowAnonymousOperation] Task ReadAsync(int value, CancellationToken cancellationToken); }")]
    public void Unsupported_shapes_are_diagnosed_at_the_declaration(string contract)
    {
        var result = Generate($$"""
            namespace Example;
            [ProtectedService(typeof(IImplementation), typeof(Policy))]
            internal {{contract}}
            """, out _);
        AssertRejected(result, "ELSAAUTH002");
    }

    [Theory]
    [InlineData("[RequiresPermission(\"read\")] Task ReadAsync(CancellationToken cancellationToken);")]
    [InlineData("[AllowAnonymousOperation] Task MissingAsync(CancellationToken cancellationToken);")]
    [InlineData("[AllowAnonymousOperation] Task<int> ReadAsync(CancellationToken cancellationToken);")]
    [InlineData("[RequiresPermission(\"write\")] Task WriteAsync(int value, CancellationToken cancellationToken);")]
    [InlineData("[AllowAnonymousOperation] Task WriteAsync(string? value, CancellationToken cancellationToken);")]
    [InlineData("[RequiresPermission(\"write\")] Task SaveAsync(string? value, CancellationToken cancellationToken);")]
    [InlineData("[AllowAnonymousOperation] Task<string> FindAsync(string key, CancellationToken cancellationToken);")]
    public void A_missing_or_incompatible_binding_rejects_the_service(string declaration)
    {
        var result = Generate($$"""
            namespace Example;
            [ProtectedService(typeof(IImplementation), typeof(Policy))]
            public partial interface IExample
            {
                {{declaration}}
            }
            """, out _);
        AssertRejected(result, "ELSAAUTH003");
    }

    [Theory]
    [InlineData("string name, string tenantId", "string tenantId, string name")]
    [InlineData("string tenantId, string name", "string name, string tenantId")]
    [InlineData("string tenantId, string name", "string tenantId, string connectionId")]
    public void Parameters_of_the_same_type_must_match_by_name_in_both_bindings(string implementation, string policy)
    {
        var result = Generate($$"""
            namespace Example;
            internal interface ILookup
            {
                Task ReadAsync({{implementation}}, CancellationToken cancellationToken);
            }
            internal sealed class LookupPolicy
            {
                public Task<OperationAuthorization> AuthorizeAsync(string permission, {{policy}}, CancellationToken cancellationToken) =>
                    Task.FromResult(OperationAuthorization.Granted);
            }
            [ProtectedService(typeof(ILookup), typeof(LookupPolicy))]
            public partial interface IExample
            {
                [RequiresPermission("read")] Task ReadAsync(string tenantId, string name, CancellationToken cancellationToken);
            }
            """, out _);
        AssertRejected(result, "ELSAAUTH003");
    }

    [Fact]
    public void An_implicit_conversion_cannot_select_a_broader_policy()
    {
        var result = Generate("""
            namespace Example;
            internal sealed class BroadPolicy
            {
                public Task<OperationAuthorization> AuthorizeAsync(string permission, object value, CancellationToken cancellationToken) =>
                    Task.FromResult(OperationAuthorization.Granted);
            }
            [ProtectedService(typeof(IImplementation), typeof(BroadPolicy))]
            public partial interface IExample
            {
                [RequiresPermission("write")] Task WriteAsync(string value, CancellationToken cancellationToken);
            }
            """, out _);
        AssertRejected(result, "ELSAAUTH003");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Anonymous_and_protected_operations_compile_with_or_without_a_try_view(bool generateTry)
    {
        var result = Generate($$"""
            namespace Example;
            [ProtectedService(typeof(IImplementation), typeof(Policy))]
            public partial interface IExample
            {
                [AllowAnonymousOperation]
                Task ReadAsync(CancellationToken cancellationToken = default);
                [RequiresPermission("write")]
                {{(generateTry ? "[GenerateTry]" : "")}}
                Task WriteAsync(string value, CancellationToken cancellationToken = default);
            }
            """, out var compilation);

        Assert.Empty(result.Diagnostics);
        Assert.Single(result.GeneratedTrees);
        Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var contract = compilation.GetTypeByMetadataName("Example.IExample")!;
        Assert.Single(contract.GetMembers("Can"));
        Assert.Equal(generateTry, contract.GetMembers("Try").Length == 1);
        var attempts = compilation.GetTypeByMetadataName("Example.IExampleAttempts");
        if (generateTry)
        {
            var method = Assert.IsAssignableFrom<IMethodSymbol>(Assert.Single(attempts!.GetMembers()));
            Assert.Equal("WriteAsync", method.Name);
            Assert.Equal("Task<OperationAuthorization>", method.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
        }
        else
            Assert.Null(attempts);
    }

    [Fact]
    public void Try_preserves_the_nullable_result_of_a_lookup()
    {
        var result = Generate("""
            #nullable enable
            namespace Example;
            [ProtectedService(typeof(IImplementation), typeof(KeyLookupPolicy))]
            public partial interface IExample
            {
                [RequiresPermission("read"), GenerateTry]
                Task<string?> FindAsync(string key, CancellationToken cancellationToken);
            }
            """, out var compilation);

        Assert.Empty(result.Diagnostics);
        Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var attempts = compilation.GetTypeByMetadataName("Example.IExampleAttempts")!;
        var method = Assert.IsAssignableFrom<IMethodSymbol>(Assert.Single(attempts.GetMembers("FindAsync")));
        Assert.Equal("Task<AuthorizationAttempt<string?>>", method.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
    }

    [Fact]
    public void Nullable_reference_defaults_are_preserved_on_both_generated_views()
    {
        var result = Generate("""
            #nullable enable
            namespace Example;
            [ProtectedService(typeof(IImplementation), typeof(Policy))]
            public partial interface IExample
            {
                [RequiresPermission("write"), GenerateTry]
                Task UpdateAsync(int @event, string? value = null, CancellationToken cancellationToken = default);
            }
            """, out var compilation);

        Assert.Empty(result.Diagnostics);
        Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        foreach (var name in new[] { "Example.IExamplePermissions", "Example.IExampleAttempts" })
        {
            var type = compilation.GetTypeByMetadataName(name)!;
            var method = Assert.IsAssignableFrom<IMethodSymbol>(Assert.Single(type.GetMembers("UpdateAsync")));
            Assert.True(method.Parameters[1].IsOptional);
            Assert.Null(method.Parameters[1].ExplicitDefaultValue);
        }
    }

    private static void AssertRejected(GeneratorDriverRunResult result, string id)
    {
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(id, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("Contract.cs", diagnostic.Location.SourceTree!.FilePath);
        Assert.Empty(result.GeneratedTrees);
    }

    private static GeneratorDriverRunResult Generate(string contract, out Compilation compilation)
    {
        var input = CSharpCompilation.Create("Example.Core",
            [CSharpSyntaxTree.ParseText(Preamble, path: "Types.cs"), CSharpSyntaxTree.ParseText(contract, path: "Contract.cs")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(ProtectedServiceAttribute).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location),
                MetadataReference.CreateFromFile(System.Reflection.Assembly.Load("System.Runtime").Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        Assert.Empty(input.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var driver = CSharpGeneratorDriver.Create(new ProtectedServiceGenerator().AsSourceGenerator());
        return driver.RunGeneratorsAndUpdateCompilation(input, out compilation, out _).GetRunResult();
    }
}
