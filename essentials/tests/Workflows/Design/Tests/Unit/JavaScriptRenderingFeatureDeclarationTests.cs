using System.Text.Json;
using Elsa.Events;
using Elsa.Expressions.JavaScript.Rendering;
using Elsa.Expressions.JavaScript.Rendering.Core.Models;
using Elsa.Testing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Design.Tests.Unit;

/// <summary>
/// The declaration settings on <see cref="JavaScriptRenderingFeature"/> must reach the rendered document (#2746).
/// </summary>
public sealed class JavaScriptRenderingFeatureDeclarationTests
{
    private const string GreetFunction = "declare function greet(name: string): string;";
    private const string WidgetType = "declare class Widget {";
    private const string TenantIdVariable = "declare const tenantId: string;";

    [Fact]
    public async Task Rendered_document_has_none_of_the_sample_declarations_when_the_feature_is_not_configured()
    {
        var document = await RenderDeclarationsAsync(new JavaScriptRenderingFeature());

        Assert.DoesNotContain(GreetFunction, document);
        Assert.DoesNotContain(WidgetType, document);
        Assert.DoesNotContain(TenantIdVariable, document);
    }

    [Fact]
    public async Task Function_declarations_set_on_the_feature_are_rendered()
    {
        var feature = new JavaScriptRenderingFeature
        {
            FunctionDeclarations = [new JavaScriptFunctionDeclaration("greet", "string", new JavaScriptParameterDeclaration("name", "string"))]
        };

        var document = await RenderDeclarationsAsync(feature);

        Assert.Contains(GreetFunction, document);
    }

    [Fact]
    public async Task Type_declarations_set_on_the_feature_are_rendered()
    {
        var feature = new JavaScriptRenderingFeature
        {
            TypeDeclarations = [new JavaScriptTypeDeclaration { Name = "Widget", Properties = [new JavaScriptPropertyDeclaration { Name = "size", Type = "number" }] }]
        };

        var document = await RenderDeclarationsAsync(feature);

        Assert.Contains(WidgetType, document);
        Assert.Contains("size: number;", document);
    }

    [Fact]
    public async Task Variable_declarations_set_on_the_feature_are_rendered()
    {
        var feature = new JavaScriptRenderingFeature
        {
            VariableDeclarations = [new JavaScriptVariableDeclaration("tenantId", "string", "const")]
        };

        var document = await RenderDeclarationsAsync(feature);

        Assert.Contains(TenantIdVariable, document);
    }

    [Fact]
    public async Task Declarations_set_on_the_feature_are_rendered_with_the_common_types()
    {
        var feature = new JavaScriptRenderingFeature
        {
            VariableDeclarations = [new JavaScriptVariableDeclaration("tenantId", "string", "const")]
        };

        var document = await RenderDeclarationsAsync(feature);

        Assert.Contains(TenantIdVariable, document);
        Assert.Contains("declare class Guid {", document);
    }

    /// <summary>
    /// The declarations document as the public rendering endpoint serves it. The document factory and renderer behind
    /// the endpoint are internal to the rendering feature, so the test reads the endpoint's response.
    /// </summary>
    private static async Task<string> RenderDeclarationsAsync(JavaScriptRenderingFeature feature)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRouting();
        new EventsFeature().ConfigureServices(services);
        feature.ConfigureServices(services);
        new JavaScriptRenderingEndpointsFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();

        var routes = new TestEndpointRouteBuilder(provider);
        new JavaScriptRenderingEndpointsFeature().MapEndpoints(routes, environment: null);
        var endpoint = routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Single(candidate => candidate.RoutePattern.RawText == "javascript/documents/render");

        await using var scope = provider.CreateAsyncScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider, Response = { Body = new MemoryStream() } };
        await endpoint.RequestDelegate!(context);

        context.Response.Body.Position = 0;
        using var response = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.True(response.RootElement.GetProperty("success").GetBoolean(), response.RootElement.ToString());
        return response.RootElement.GetProperty("document").GetString()!.ReplaceLineEndings("\n");
    }
}
