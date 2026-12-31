using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using CShells.Features;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Publishing.Api;
using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Elsa.Workflows.Runtime.Hosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Architecture.Tests;

public sealed class RuntimeExecutionSliceDependencyTests
{
    [Fact]
    public void RuntimeCore_DoesNotReferenceWorkflowDesignOrPublishing()
    {
        AssertNoReferences(
            typeof(WorkflowExecutable).Assembly,
            "Elsa.Workflows.Design.",
            "Elsa.Workflows.Publishing.");
    }

    [Fact]
    public void RuntimeApi_DoesNotReferenceWorkflowDesignOrPublishing()
    {
        AssertNoReferences(
            typeof(WorkflowsRuntimeApiFeature).Assembly,
            "Elsa.Workflows.Design.",
            "Elsa.Workflows.Publishing.");
    }

    [Fact]
    public void PublishingApi_DoesNotReferenceRuntimeApi()
    {
        AssertNoReferences(
            typeof(WorkflowsPublishingApiFeature).Assembly,
            "Elsa.Workflows.Runtime.Api");
    }

    [Fact]
    public void PublishingEngine_DoesNotReferenceClassicRuntimeOrItsApi()
    {
        var engine = typeof(Elsa.Workflows.Publishing.WorkflowsPublishingFeature).Assembly;
        AssertNoReferences(engine, "Elsa.Workflows.Runtime.Api");
        Assert.DoesNotContain(engine.GetReferencedAssemblies(), reference => reference.Name == "Elsa.Workflows.Runtime");
        Assert.DoesNotContain(typeof(Elsa.Workflows.Runtime.Extensions.WorkflowPublicationDefaults).Assembly.GetReferencedAssemblies(),
            reference => reference.Name == "Elsa.Workflows.Runtime");
    }

    [Fact]
    public void In_process_engine_hosting_has_no_workflow_REST_project_dependency()
    {
        var hosting = typeof(WorkflowsEngineHostingFeature).Assembly;
        string[] transport = ["Elsa.Workflows.Runtime.Api", "Elsa.Api.", "CShells.AspNetCore"];
        AssertNoReferences(hosting, transport);
        var assetsPath = Path.Join(RepoPaths.RepoRoot, "engine", "src", "Hosting", "obj", "project.assets.json");
        using var assets = JsonDocument.Parse(File.ReadAllBytes(assetsPath));
        Assert.DoesNotContain(assets.RootElement.GetProperty("libraries").EnumerateObject(),
            library => transport.Any(prefix => library.Name.StartsWith(prefix, StringComparison.Ordinal)));
        var web = typeof(WorkflowsRuntimeHostingFeature).Assembly;
        Assert.Equal("Elsa.Workflows.Runtime.Hosting", web.GetName().Name);
        Assert.Contains(web.GetReferencedAssemblies(), reference => reference.Name == hosting.GetName().Name);
        AssertNoReferences(web, "Elsa.Activities.Http", "Elsa.Http", "Elsa.Workflows.Runtime.Http");
        var http = typeof(Elsa.Activities.Http.ActivitiesHttpFeature).Assembly;
        Assert.Contains(http.GetTypes(), type => type.Name == "HttpWorkflowRequestHandler");
        AssertNoReferences(http, "Elsa.Workflows.Runtime.Hosting", "Elsa.Workflows.Engine.Hosting");
        AssertNoReferences(typeof(WorkflowsRuntimeApiFeature).Assembly,
            "Elsa.Workflows.Engine.Hosting", "Elsa.Workflows.Engine.Persistence", "Elsa.Actors.Persistence");
        Assert.DoesNotContain(typeof(WorkflowsRuntimeApiFeature).Assembly.GetReferencedAssemblies(), reference => reference.Name == "Elsa.Workflows.Engine");
    }

    [Fact]
    public void EngineDoesNotShipHttpActivitiesRoutingOrOutboundTransportTypes()
    {
        Type[] engine = [typeof(WorkflowRunHeader),
            typeof(Elsa.Workflows.Engine.Serving.WorkflowsEngineFeature), typeof(WorkflowsRuntimeHostingFeature),
            typeof(WorkflowsEngineHostingFeature)];
        var legacy = new HashSet<string>(StringComparer.Ordinal)
        {
            "HttpEndpoint", "WriteHttpResponse", "HttpRequest", "HttpResponse", "HttpTrigger", "HttpFields", "HttpRouteTemplate",
            "HttpRouteMatcher", "HttpRoutes", "EngineHttpEdge", "EngineHttpRequestHandler", "EngineHttpRequestFields",
            "NativeHttpOptions", "INativeHttpConnectionMask", "HttpSendEffect", "OutboundHttpRequest", "HttpConnectionMask"
        };
        var assemblies = engine.Select(type => type.Assembly).Distinct();
        Assert.DoesNotContain(assemblies.SelectMany(assembly => assembly.GetTypes()),
            type => legacy.Contains(type.Name) || type.Name.Contains("Http", StringComparison.OrdinalIgnoreCase));
        foreach (var assembly in assemblies)
            AssertNoReferences(assembly, "Elsa.Activities.Http", "Elsa.Http", "Elsa.Workflows.Runtime.Http");
    }

    [Fact]
    public void EngineHasNoDecisionActivityOrModuleDependency()
    {
        Type[] engine = [typeof(WorkflowRunHeader),
            typeof(Elsa.Workflows.Engine.Serving.WorkflowsEngineFeature), typeof(WorkflowsRuntimeHostingFeature),
            typeof(WorkflowsEngineHostingFeature)];
        foreach (var assembly in engine.Select(type => type.Assembly).Distinct())
        {
            AssertNoReferences(assembly, "Elsa.Decisions");
            Assert.DoesNotContain(assembly.GetTypes(), type => type.Name is "EvaluateDecision" or
                "INativeDecisions" or "IInvocationDecisionEvaluator" or "NativeDecisionRequest" or "NativeDecisionResult");
        }
    }

    [Fact]
    public void The_engine_composes_no_JavaScript_evaluator_for_registered_activities()
    {
        Type[] engine = [typeof(WorkflowRunHeader), typeof(Elsa.Workflows.Engine.Serving.WorkflowsEngineFeature),
            typeof(WorkflowsRuntimeHostingFeature), typeof(WorkflowsEngineHostingFeature)];
        foreach (var assembly in engine.Select(type => type.Assembly).Distinct())
            AssertNoReferences(assembly, "Elsa.Expressions.JavaScript");
        AssertNoReferences(typeof(Elsa.Activities.Scripting.ActivitiesScriptingFeature).Assembly, "Elsa.Workflows.Engine.Model");
    }

    [Fact]
    public void NativeEngineHasNoActivityTypeCatalog()
    {
        var native = typeof(WorkflowRunHeader).Assembly;
        Assert.DoesNotContain(native.GetTypes(), type => type.FullName is
            "Elsa.Workflows.Engine.Model.NativeActivityCatalog" or "Elsa.Workflows.Engine.Model.NativeActivityUnsupportedException");
    }

    [Fact]
    public void EngineMapperDoesNotShipPrototypeActivityShapeRules()
    {
        var engine = typeof(Elsa.Workflows.Engine.Serving.WorkflowsEngineFeature).Assembly;
        Assert.DoesNotContain(engine.GetTypes(), type => type.FullName is
            "Elsa.Workflows.Engine.Serving.NativeActivityShape" or
            "Elsa.Workflows.Engine.Serving.InputRule" or
            "Elsa.Workflows.Engine.Serving.AbsentDefault" or
            "Elsa.Workflows.Engine.Serving.ResultProjection");
    }

    [Fact]
    public void EngineLeafInvocationDoesNotResolveImplementationsFromClrAliases()
    {
        var engine = typeof(Elsa.Workflows.Engine.Serving.WorkflowsEngineFeature).Assembly;
        var invocation = engine.GetType("Elsa.Workflows.Engine.Serving.RegisteredLeafInvocation", throwOnError: true)!;
        Assert.Empty(Assert.Single(invocation.GetConstructors()).GetParameters());
        Assert.Null(engine.GetType("Elsa.Workflows.Engine.Serving.EngineHostCapabilities", throwOnError: true)!.GetProperty("HostedActivities",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic));
    }

    [Fact]
    public void EngineMapperDoesNotNamePrototypeDispatchOrDecisionMetadata()
    {
        var values = ReadAssemblyStrings(typeof(Elsa.Workflows.Engine.Serving.WorkflowsEngineFeature).Assembly);
        Assert.DoesNotContain("CancelChildOnParentCancellation", values);
        Assert.DoesNotContain("Elsa.EvaluateDecision", values);
        Assert.DoesNotContain("decisions.artifact.v2", values);
    }

    [Fact]
    public void EnginePackagesDoNotNameRegisteredActivities()
    {
        Assembly[] engine =
        [
            typeof(WorkflowExecutable).Assembly,
            typeof(WorkflowRunHeader).Assembly,
            typeof(Elsa.Workflows.Runtime.Graph.FlowchartEngines).Assembly,
            typeof(Elsa.Workflows.Engine.Serving.WorkflowsEngineFeature).Assembly,
            typeof(WorkflowsEngineHostingFeature).Assembly,
            typeof(WorkflowsRuntimeApiFeature).Assembly,
            typeof(WorkflowsRuntimeHostingFeature).Assembly,
            typeof(Elsa.Workflows.Runtime.Scheduling.WorkflowsRuntimePreparedStandaloneRecurringTriggersFeature).Assembly,
            typeof(Elsa.Workflows.Runtime.ActivationChannels.WorkflowsActivationChannelsFeature).Assembly,
            typeof(Elsa.Workflows.Engine.Actors.IEngineStoreProvider).Assembly,
#pragma warning disable ELSAEXP001 // Locate the three experimental store assemblies for this dependency check.
            typeof(Elsa.Actors.Storage.StoreException).Assembly,
            typeof(Elsa.Actors.Persistence.EntityFrameworkCore.Commits.ActorDb).Assembly,
            typeof(Elsa.Actors.Persistence.Schema.EntityFrameworkCore.ActorMappings).Assembly,
#pragma warning restore ELSAEXP001
            typeof(Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.EngineDb).Assembly,
            typeof(Elsa.Workflows.Engine.Persistence.Sqlite.SqliteEmbeddedFoundation).Assembly,
            typeof(Elsa.Workflows.Engine.Persistence.Server.ServerFoundation).Assembly,
            typeof(RuntimeArtifactsEntityFrameworkCoreFeature).Assembly,
            typeof(RuntimePreparedStandaloneEntityFrameworkCoreFeature).Assembly,
            typeof(RuntimeDbContext).Assembly,
            typeof(Elsa.Workflows.Runtime.Services.Executables.WorkflowExecutableInputValidator).Assembly
        ];
        Assert.Equal(engine.Length, engine.Distinct().Count());
        IShellFeature[] modules =
        [
            new Elsa.Activities.Bpmn.ActivitiesBpmnFeature(),
            new Elsa.Activities.Compensation.ActivitiesCompensationFeature(),
            new Elsa.Activities.ControlFlow.ActivitiesControlFlowFeature(),
            new Elsa.Activities.DispatchWorkflow.Design.DispatchWorkflowDesignFeature(),
            new Elsa.Activities.Flowchart.ActivitiesFlowchartFeature(),
            new Elsa.Activities.Graph.Runtime.GraphActivitiesRuntimeHostingFeature(),
            new Elsa.Activities.Http.ActivitiesHttpFeature(),
            new Elsa.Activities.Primitives.ActivitiesPrimitivesFeature(),
            new Elsa.Activities.Scheduling.ActivitiesSchedulingFeature(),
            new Elsa.Activities.Scripting.ActivitiesScriptingFeature(),
            new Elsa.Activities.Sequence.ActivitiesSequenceFeature(),
            new Elsa.Decisions.Workflows.DecisionsWorkflowsFeature(),
            new Elsa.UserTasks.UserTasksRuntimeFeature()
        ];
        var services = new ServiceCollection();
        foreach (var module in modules)
            module.ConfigureServices(services);
        new Elsa.Workflows.Engine.Serving.WorkflowsEngineFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Elsa.Activities.IActivityRegistry>();
        var activityKeys = registry.All.Select(registration => registration.Descriptor.Type).ToHashSet(StringComparer.Ordinal);
        Assert.Contains(Elsa.UserTasks.CreateUserTask.ActivityType, activityKeys);

        // Keep the original Event and scheduling coverage even if those modules leave this fixture.
        activityKeys.UnionWith([
            "Elsa.Event", "Elsa.Timer", "Elsa.Cron", "Elsa.Delay",
            "Elsa.Workflows.Engine.Model.Event", "Elsa.Workflows.Engine.Model.Timer", "Elsa.Workflows.Engine.Model.Cron", "Elsa.Workflows.Engine.Model.Delay"
        ]);

        var violations = engine.SelectMany(assembly =>
            ReadAssemblyStrings(assembly).Intersect(activityKeys, StringComparer.Ordinal)
                .Select(key => $"{assembly.GetName().Name}: {key}"));

        Assert.Empty(violations);
    }

    private static IReadOnlyList<string> ReadAssemblyStrings(Assembly assembly)
    {
        using var stream = File.OpenRead(assembly.Location);
        using var image = new PEReader(stream);
        var metadata = image.GetMetadataReader();
        var values = new List<string>();
        if (metadata.GetHeapSize(HeapIndex.UserString) > 1)
            for (var handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = metadata.GetNextHandle(handle))
                values.Add(metadata.GetUserString(handle));

        for (var row = 1; row <= metadata.GetTableRowCount(TableIndex.Constant); row++)
        {
            var constant = metadata.GetConstant(MetadataTokens.ConstantHandle(row));
            if (constant.TypeCode == ConstantTypeCode.String)
            {
                var reader = metadata.GetBlobReader(constant.Value);
                values.Add(reader.ReadUTF16(reader.Length));
            }
        }

        return values;
    }

    [Fact]
    public void NativeEngineShipsOnlyTheFourWaitsAndFiveEffects()
    {
        var types = typeof(WorkflowRunHeader).Assembly.GetTypes();
        var trigger = types.Single(type => type.FullName == "Elsa.Workflows.Engine.Model.Trigger");
        var effect = types.Single(type => type.FullName == "Elsa.Workflows.Engine.Model.Effect");

        Assert.Equal(new[] { "ChildTrigger", "KeyTrigger", "RegisteredWorkTrigger", "TimerTrigger" },
            types.Where(type => type.IsSubclassOf(trigger))
                .Select(type => type.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "DetachedRegisteredWorkEffect", "DispatchEffect", "ExitEffect", "PublishKeyEffect", "RegisteredResponseEffect" },
            types.Where(type => type.IsSubclassOf(effect))
                .Select(type => type.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(types, type => type.FullName is "Elsa.Workflows.Engine.Model.SendEmail" or "Elsa.Workflows.Engine.Model.NativeOutbound");
    }

    [Fact]
    public void EngineModules_DoNotReferenceTheClassicRunner()
    {
        foreach (var module in new[] { typeof(WorkflowsRuntimeApiFeature), typeof(WorkflowsEngineHostingFeature) })
            Assert.DoesNotContain(module.Assembly.GetReferencedAssemblies(),
                reference => reference.Name == "Elsa.Workflows.Runtime");
    }

    [Fact]
    public void RetainedRuntimeAndPublishingEf_DoNotReferenceClassicRuntimePersistence()
    {
        foreach (var module in new[] { typeof(RuntimeArtifactsEntityFrameworkCoreFeature),
                     typeof(RuntimePreparedStandaloneEntityFrameworkCoreFeature), typeof(PublishingEntityFrameworkCoreFeature) })
            Assert.DoesNotContain(module.Assembly.GetReferencedAssemblies(),
                reference => reference.Name is "Elsa.Workflows.Runtime" or "Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore");
    }

    private static void AssertNoReferences(System.Reflection.Assembly assembly, params string[] forbiddenPrefixes)
    {
        var forbidden = assembly
            .GetReferencedAssemblies()
            .Select(name => name.Name)
            .OfType<string>()
            .Where(name => forbiddenPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
            .ToArray();

        Assert.True(forbidden.Length == 0, string.Join(Environment.NewLine, forbidden));
    }
}
