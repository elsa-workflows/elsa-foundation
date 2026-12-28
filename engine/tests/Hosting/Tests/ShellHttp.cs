using Elsa.Workflows.Engine.Serving;
using CShells;
using Elsa.Activities.Http;
using Elsa.Persistence.Core;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Publishes workflows in a shell and sends requests to the endpoint that the shipped HTTP module maps, without a web server.</summary>
internal static class ShellHttp
{
    private static readonly ActivitiesHttpFeature Module = new();

    public static void Add(IServiceCollection services, TimeSpan requestTimeout)
    {
        services.AddRouting();
        services.AddSingleton(new ShellSettings { Id = new ShellId("tests") });
        services.AddSingleton(typeof(Elsa.Http.Core.Faults.IHttpEndpointFaultHandler),
            Type.GetType(new Elsa.Workflows.Runtime.Http.WorkflowsRuntimeStandaloneHttpFeature().FaultHandlerType, throwOnError: true)!);
        new ActivitiesHttpFeature { SyncRequestTimeout = requestTimeout }.ConfigureServices(services);
    }

    public static async Task<WorkflowActivationResult> PublishAsync(IServiceProvider scope, WorkflowExecutable executable, CancellationToken token)
    {
        await scope.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
        var identity = executable.Identity;
        var now = DateTimeOffset.UtcNow;
        var source = new WorkflowExecutableSourceReference("candidate", identity.ArtifactId, "definition", identity.DefinitionId,
            identity.ArtifactVersion, identity.DefinitionId, identity.DefinitionVersionId, identity.ArtifactVersion, now, now,
            WorkflowExecutableReferenceScope.Published);
        var published = await scope.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(new(executable, source,
            EngineServing.DefaultSlotName, "publish-" + identity.DefinitionId, WorkflowActivationSource.Publishing, 0), token);
        Assert.True(published.Succeeded, published.Diagnostic);
        return published;
    }

    /// <summary>Posts to a workflow route and returns the status, headers and body of the answer.</summary>
    public static async Task<(int StatusCode, IHeaderDictionary Headers, byte[] Body)> PostAsync(IServiceProvider services, string route, CancellationToken token)
    {
        await using var scope = services.CreateAsyncScope();
        using var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider, RequestAborted = token };
        var path = $"{ShippedHttp.BasePath}/{route}";
        context.Request.Path = path;
        context.Request.Method = HttpMethods.Post;
        context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget = path;
        context.Response.Body = body;
        await ShippedHttp.WorkflowEndpoint(Module, services)(context);
        return (context.Response.StatusCode, context.Response.Headers, body.ToArray());
    }
}
