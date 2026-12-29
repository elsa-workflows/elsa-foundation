using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Architecture.Tests.EmbeddedOperationsFixture;

namespace Elsa.Architecture.Tests;

public sealed class EmbeddedOperationsDeclarationTests
{
    private const string Required = "[RequirePermission(\"secrets.rotate\")]";

    [Theory]
    [InlineData("")]
    [InlineData("[RequirePermission(\" \")]")]
    [InlineData("[AllowAnonymous] " + Required)]
    public void Missing_or_conflicting_policies_fail_on_the_declared_operation(string declaration)
    {
        var source = Contract.Replace(Required, declaration, StringComparison.Ordinal);
        AssertPolicyError(source, "RotateAsync(RotationInput");
    }

    [Fact]
    public void Permission_on_one_overload_cannot_cover_another()
    {
        var source = Contract.Insert(Contract.LastIndexOf('}'), "Task<string> RotateAsync(string id);");
        AssertPolicyError(source, "RotateAsync(string)");
    }

    [Fact]
    public void Explicit_anonymous_access_compiles()
    {
        var source = Contract.Replace(Required, "[AllowAnonymous]", StringComparison.Ordinal);
        var (output, diagnostics) = Generate(source, client: true);
        Assert.Empty(diagnostics);
        Assert.Empty(output.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }

    [Fact]
    public void Without_opt_in_only_the_preview_is_generated()
    {
        var source = Contract.Replace("[GenerateTry]", "", StringComparison.Ordinal);
        var (output, diagnostics) = Generate(source);
        Assert.Empty(diagnostics);
        Assert.Empty(output.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var contract = output.GetTypeByMetadataName("Rotation.ISecretAdministration")!;
        Assert.Single(contract.GetMembers("Can"));
        Assert.Empty(contract.GetMembers("Try"));
        Assert.Null(output.GetTypeByMetadataName("Rotation.IRotationAttempt"));
    }

    [Fact]
    public async Task An_anonymous_overload_cannot_replace_the_policy_on_rotation()
    {
        var source = Contract.Insert(Contract.LastIndexOf('}'), """
            [AllowAnonymous]
            Task<string> RotateAsync(string id, CancellationToken cancellationToken) => Task.FromResult(id);
            """);
        var example = Load(source, "RotationWithOverload");
        var probe = new RotationProbe { Permission = null };
        var services = new ServiceCollection();
        example.Register(services, probe, RotationSelection.Default, feature: false);
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        await Assert.ThrowsAsync<RotationDeniedException>(() => example.RotateAsync(scope.ServiceProvider, Input));
        Assert.Equal(1, probe.Checks);
        Assert.Empty(probe.Writes);
    }

    private static void AssertPolicyError(string source, string operation)
    {
        var (output, diagnostics) = Generate(source);
        var error = Assert.Single(diagnostics);
        Assert.Equal("ROTATE001", error.Id);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal("Contract.cs", error.Location.SourceTree!.FilePath);
        Assert.Contains(operation, error.GetMessage().Replace("Elsa.Architecture.Tests.", "", StringComparison.Ordinal));
        Assert.Null(output.GetTypeByMetadataName("Rotation.ProtectedRotation"));
    }
}
