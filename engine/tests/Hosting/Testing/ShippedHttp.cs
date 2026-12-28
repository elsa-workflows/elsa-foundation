using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using CShells;
using Elsa.Activities;
using Elsa.Activities.Http;
using Elsa.Http.Core.Faults;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Http;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Hosting.Testing;

/// <summary>The shipped HTTP module over any ingress, for checks that host the workflow engine without a shell.</summary>
internal sealed class ShippedHttp
{
    public const string BasePath = "/workflows/http";
    public const string WorkflowInstanceIdHeader = "x-elsa-workflow-instance-id";

    private readonly ServiceProvider _services;
    private readonly ActivitiesHttpFeature _module;
    private readonly ServedEvents _events;

    public ShippedHttp(EngineHostCapabilities capabilities, TimeSpan requestTimeout)
    {
        _module = new ActivitiesHttpFeature { SyncRequestTimeout = requestTimeout };
        _events = new ServedEvents(this);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRouting();
        services.AddSingleton(new ShellSettings { Id = new ShellId("checks") });
        services.AddSingleton(typeof(IHttpEndpointFaultHandler), Type.GetType(new WorkflowsRuntimeStandaloneHttpFeature().FaultHandlerType, throwOnError: true)!);
        services.AddSingleton<IWorkflowEvents>(_events);
        services.AddSingleton(new RuntimeTriggerCapabilities(storedPublishStarts: true)
            { ServedRequestStarts = true, ServedRequestWaits = capabilities.RequestWaits });
        _module.ConfigureServices(services);
        _services = services.BuildServiceProvider();
        Serving = new(capabilities, null, [.. _services.GetKeyedServices<ITriggerIndex>(TriggerReach.Request)]);
    }

    public EngineServing Serving { get; }

    /// <summary>Serves <paramref name="executable"/> and its routes.</summary>
    public async ValueTask ServeAsync(WorkflowExecutable executable, CancellationToken cancellationToken)
    {
        Serving.Serve(Compiled.MapShipped(executable, Serving.Capabilities));
        foreach (var index in _services.GetKeyedServices<ITriggerIndex>(TriggerReach.Request))
            await index.ApplyAsync(Serving.Slots.SelectMany(slot => EngineActivationCoordinator.DescribeTriggers(
                slot.Workflow, index.ActivityTypes, slot.PublishStarts, slot)).ToArray(), Serving.Generation, cancellationToken);
    }

    /// <summary>Maps the module's workflow endpoint, which sends to <paramref name="ingress"/> as <paramref name="tenant"/>.</summary>
    public void Map(WebApplication app, ActorCore.BoundScope tenant, ActorCore.IIngress ingress)
    {
        _events.Connect(tenant, ingress);
        var workflows = WorkflowEndpoint(_module, _services);
        app.Map(BasePath + "/{**path}", async context =>
        {
            await using var scope = _services.CreateAsyncScope();
            context.RequestServices = scope.ServiceProvider;
            await workflows(context);
        });
    }

    /// <summary>The endpoint that <paramref name="module"/> maps for the routes of workflows.</summary>
    public static RequestDelegate WorkflowEndpoint(ActivitiesHttpFeature module, IServiceProvider services)
    {
        var endpoints = new Endpoints(services);
        module.MapEndpoints(endpoints, null);
        return endpoints.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Single(endpoint => endpoint.RoutePattern.Parameters is [{ IsCatchAll: true }]).RequestDelegate!;
    }

    /// <summary>The run that a request to a route without parameters starts.</summary>
    public ActorCore.StartSpec Start(string method, string path)
    {
        var (slot, node) = Serving.HttpStart(method, path) ?? throw new InvalidOperationException($"No workflow starts on {method} {path}.");
        return Start(slot, node, Request(method, path));
    }

    /// <summary>The payload that a request without a body delivers.</summary>
    public static JsonObject Request(string method, string path, params (string Name, string Value)[] routeValues) => new()
    {
        ["method"] = method, ["path"] = "/" + path, ["endpointPath"] = path,
        ["routeValues"] = new JsonObject(routeValues.Select(value => KeyValuePair.Create(value.Name, (JsonNode?)value.Value)))
    };

    private static ActorCore.StartSpec Start(EngineServedSlot slot, string node, JsonNode? payload) =>
        WorkflowActor.Start(NativeExecutionModel.Start(slot.Workflow.Id, slot.RequestStartMode, null, node, payload, slot.DefinitionId)
            with { ExecutableSelection = slot.Workflow.ExecutableSelection });

    /// <summary>Sends the module's requests to an ingress as the engine shell does, without a publication to protect.</summary>
    private sealed class ServedEvents(ShippedHttp http) : IWorkflowEvents
    {
        private (ActorCore.BoundScope Tenant, ActorCore.IIngress Ingress)? _target;

        internal void Connect(ActorCore.BoundScope tenant, ActorCore.IIngress ingress) => _target = (tenant, ingress);

        public ValueTask PublishAsync(string key, JsonElement? payload, PublishOptions options, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The HTTP module only sends requests.");

        public async ValueTask<EventReply> RequestAsync(string key, JsonElement? payload, RequestOptions options, CancellationToken cancellationToken)
        {
            var (tenant, ingress) = _target ?? throw new InvalidOperationException("Map the endpoint before sending requests.");
            if (options.StartWithoutReply) throw new NotSupportedException("These checks send only requests that hold for a reply.");
            var input = payload?.GetRawText();
            ActorCore.Target target = new ActorCore.Target.Event(key) { SingleWait = !options.AllowMultipleWaiters };
            var kind = ActorCore.Kinds.Event;
            if (options.ServedStart is { } served)
            {
                if (http.Serving.ResolveRequestStart(served, key) is not var (slot, node)) return new(EventReplyStatus.NoReceiver);
                target = new ActorCore.Target.Start(Start(slot, node, input is null ? null : JsonNode.Parse(input)));
                (kind, input) = (ActorCore.Kinds.Start, null);
            }

            return EngineWorkflowEvents.DescribeReply(await ingress.RequestAsync(tenant, target, options.EventId, kind, input, null,
                new(null, options.Deadline.ToUnixTimeMilliseconds(), options.ReplyBeforeCommit), cancellationToken));
        }
    }

    private sealed class Endpoints(IServiceProvider services) : IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider => services;
        public ICollection<EndpointDataSource> DataSources { get; } = [];
        public IApplicationBuilder CreateApplicationBuilder() => new ApplicationBuilder(services);
    }
}
