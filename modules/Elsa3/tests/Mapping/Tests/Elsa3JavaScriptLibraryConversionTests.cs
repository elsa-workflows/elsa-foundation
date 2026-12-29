using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Expressions.JavaScript.Jint.Options;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Spec 1252 FR-021 to FR-024: an Elsa 3 script calls a function the Elsa 3 host injected into every engine. With that
/// text configured as a JavaScript library of the converting host, the bare call converts to the library function's
/// full name; without it, the missing-function finding names the library route.
/// </summary>
public sealed class Elsa3JavaScriptLibraryConversionTests
{
    private const string AcmeLibrary = """
        function acmeValueAt(order, path) {
          return order[path];
        }

        function validateAcmeOrder(order, results) {
          if (!acmeValueAt(order, "id")) results.errors.push({ path: "id", message: "missing" });
        }
        """;

    [Fact]
    public async Task A_bare_call_of_a_library_function_converts_to_its_full_name()
    {
        var result = await ConvertTextAsync(
            "(() => { const results = { errors: [] }; validateAcmeOrder(getVariable('Order'), results); return results.errors.length; })()",
            [Library("acme", AcmeLibrary)],
            new Elsa3Variable { Id = "v", Name = "Order", TypeName = "Object" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Contains("acme.validateAcmeOrder(variables.Order, results)", ReadExpression(result).Source, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_script_step_that_calls_a_library_function_converts()
    {
        var root = Sequence("root", Activity("node", "Elsa.RunJavaScript", ("script",
            Literal("const results = { errors: [] }; validateAcmeOrder({ id: 1 }, results); return results.errors.length;"))));

        var result = await ConversionServices.ConvertAsync(
            RealActivityCatalog.Create(),
            ConversionServices.Definition(root),
            configure: services => Configure(services, [Library("acme", AcmeLibrary)]));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        var script = JsonSerializer.Serialize(Input(Node(result.Value!.State, "node"), "script"), Elsa.Serialization.Core.JsonBaseline.Options);
        Assert.Contains("acme.validateAcmeOrder({ id: 1 }, results)", script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_library_the_call_is_a_missing_function_and_the_guidance_names_the_library_route()
    {
        var result = await ConvertTextAsync("validateAcmeOrder({}, { errors: [] })", []);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
        Assert.Contains("JavaScript calls 'validateAcmeOrder', which an Elsa 4 script cannot call", diagnostic.Message, StringComparison.Ordinal);
        // Both routes: a .NET host function, or the injected text as a library.
        Assert.Contains("'<prefix>.validateAcmeOrder'", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Contains("JavaScript library under a namespace you choose", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Contains("'Libraries' setting of the 'JavaScriptJintEngine' feature", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Contains("function declarations only", diagnostic.Guidance, StringComparison.Ordinal);
        Assert.Contains("'<namespace>.validateAcmeOrder'", diagnostic.Guidance, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_two_libraries_carry_is_refused_naming_both_and_neither_is_picked()
    {
        var result = await ConvertTextAsync(
            "validateAcmeOrder({}, { errors: [] })",
            [Library("acme", AcmeLibrary), Library("orders", "function validateAcmeOrder(order, results) { }")]);

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference);
        Assert.Contains("'acme.validateAcmeOrder', 'orders.validateAcmeOrder'", diagnostic.Message, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(diagnostic.Guidance));
        Assert.DoesNotContain(result.Diagnostics, other => other.Code == Elsa3ImportDiagnosticCodes.HostFunctionMissing);
    }

    [Fact]
    public async Task A_name_a_library_and_a_host_function_of_another_namespace_carry_is_refused_naming_both()
    {
        var result = await ConvertTextAsync(
            "validateAcmeOrder({}, { errors: [] })",
            [Library("acme", AcmeLibrary)],
            configure: services => services.AddSingleton(new JavaScriptHostFunctionDeclaration("orders.validateAcmeOrder", _ => default)));

        Assert.False(result.Succeeded);
        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.AmbiguousReference);
        Assert.Contains("'acme.validateAcmeOrder', 'orders.validateAcmeOrder'", diagnostic.Message, StringComparison.Ordinal);
    }

    private static JavaScriptLibraryOptions Library(string @namespace, string text) => new() { Namespace = @namespace, Text = text };

    // The library is configured on the engine feature, as an operator does: the converter sees its functions through the
    // same registrations the runtime uses (FR-024).
    private static void Configure(IServiceCollection services, JavaScriptLibraryOptions[] libraries) =>
        new JintFeature { Libraries = libraries }.ConfigureServices(services);

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertTextAsync(
        string expression,
        JavaScriptLibraryOptions[] libraries,
        Elsa3Variable? variable = null,
        Action<IServiceCollection>? configure = null) =>
        ConversionServices.ConvertAsync(
            RealActivityCatalog.Create(),
            ConversionServices.Definition(
                Sequence("root", Activity("node", "Elsa.WriteLine", ("text", Expression("JavaScript", expression)))),
                variables: variable is null ? [] : [variable]),
            configure: services =>
            {
                Configure(services, libraries);
                configure?.Invoke(services);
            });

    private static ExpressionDefinition ReadExpression(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> result)
    {
        var argument = Input(Node(result.Value!.State, "node"), "text");
        return (argument.Value.Value is JsonElement element ? element : JsonSerializer.SerializeToElement(argument.Value.Value))
            .Deserialize<ExpressionDefinition>(Elsa.Serialization.Core.JsonBaseline.Options)!;
    }
}
