using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using CShells.Features;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Publishing.Api;
using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Attention;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelApi;
using Elsa.Workflows.Runtime.KernelHosting;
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
            typeof(WorkflowRuntimePermissions).Assembly,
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
    public void KernelApi_DoesNotReferenceBroadRuntimeApi()
    {
        Assert.DoesNotContain(typeof(WorkflowsRuntimeKernelRetainedApiFeature).Assembly.GetReferencedAssemblies(),
            reference => reference.Name == "Elsa.Workflows.Runtime.Api");
    }

    [Fact]
    public void In_process_kernel_hosting_has_no_workflow_REST_project_dependency()
    {
        var hosting = typeof(WorkflowsRuntimeKernelInProcessHostingFeature).Assembly;
        string[] transport = ["Elsa.Workflows.Runtime.Api", "Elsa.Workflows.Runtime.KernelApi", "Elsa.Api.", "CShells.AspNetCore"];
        AssertNoReferences(hosting, transport);
        var assetsPath = Path.Join(RepoPaths.RepoRoot, "essentials", "src", "Workflows", "Runtime", "KernelInProcessHosting", "obj", "project.assets.json");
        using var assets = JsonDocument.Parse(File.ReadAllBytes(assetsPath));
        Assert.DoesNotContain(assets.RootElement.GetProperty("libraries").EnumerateObject(),
            library => transport.Any(prefix => library.Name.StartsWith(prefix, StringComparison.Ordinal)));
        var web = typeof(WorkflowsRuntimeKernelHostingFeature).Assembly;
        Assert.Equal("Elsa.Workflows.Runtime.KernelHosting", web.GetName().Name);
        Assert.Contains(web.GetReferencedAssemblies(), reference => reference.Name == hosting.GetName().Name);
        AssertNoReferences(web, "Elsa.Activities.Http", "Elsa.Http", "Elsa.Workflows.Runtime.Http");
        var http = typeof(Elsa.Activities.Http.KernelActivitiesHttpFeature).Assembly;
        Assert.Contains(http.GetTypes(), type => type.Name == "HttpWorkflowRequestHandler");
        AssertNoReferences(http, "Elsa.Workflows.Runtime.KernelHosting", "Elsa.Workflows.Runtime.KernelInProcessHosting");
        AssertNoReferences(typeof(WorkflowsRuntimeKernelRetainedApiFeature).Assembly,
            "Elsa.Workflows.Runtime.KernelInProcessHosting", "Elsa.ActorFoundation.BuiltIn");
    }

    [Fact]
    public void ActorKernelDoesNotShipHttpActivitiesRoutingOrOutboundTransportTypes()
    {
        Type[] engine = [typeof(Kernel.Native.NativeExecutionModel), typeof(Kernel.Native.Transition),
            typeof(Elsa.Workflows.Runtime.KernelHost.KernelServing), typeof(WorkflowsRuntimeKernelHostingFeature),
            typeof(WorkflowsRuntimeKernelInProcessHostingFeature)];
        var legacy = new HashSet<string>(StringComparer.Ordinal)
        {
            "HttpEndpoint", "WriteHttpResponse", "HttpRequest", "HttpResponse", "HttpTrigger", "HttpFields", "HttpRouteTemplate",
            "HttpRouteMatcher", "HttpRoutes", "KernelHttpEdge", "KernelHttpRequestHandler", "KernelHttpRequestFields",
            "NativeHttpOptions", "INativeHttpConnectionMask", "HttpSendEffect", "OutboundHttpRequest", "HttpConnectionMask"
        };
        var assemblies = engine.Select(type => type.Assembly).Distinct();
        Assert.DoesNotContain(assemblies.SelectMany(assembly => assembly.GetTypes()),
            type => legacy.Contains(type.Name) || type.Name.Contains("Http", StringComparison.OrdinalIgnoreCase));
        foreach (var assembly in assemblies)
            AssertNoReferences(assembly, "Elsa.Activities.Http", "Elsa.Http", "Elsa.Workflows.Runtime.Http");
    }

    [Fact]
    public void ActorKernelHasNoDecisionActivityOrModuleDependency()
    {
        Type[] engine = [typeof(Kernel.Native.NativeExecutionModel), typeof(Kernel.Native.Transition),
            typeof(Elsa.Workflows.Runtime.KernelHost.KernelServing), typeof(WorkflowsRuntimeKernelHostingFeature),
            typeof(WorkflowsRuntimeKernelInProcessHostingFeature)];
        foreach (var assembly in engine.Select(type => type.Assembly).Distinct())
        {
            AssertNoReferences(assembly, "Elsa.Decisions");
            Assert.DoesNotContain(assembly.GetTypes(), type => type.Name is "EvaluateDecision" or
                "INativeDecisions" or "IInvocationDecisionEvaluator" or "NativeDecisionRequest" or "NativeDecisionResult");
        }
    }

    [Fact]
    public void The_kernel_composes_no_JavaScript_evaluator_for_registered_activities()
    {
        Type[] engine = [typeof(Kernel.Native.NativeExecutionModel), typeof(Elsa.Workflows.Runtime.KernelHost.KernelServing),
            typeof(WorkflowsRuntimeKernelHostingFeature), typeof(WorkflowsRuntimeKernelInProcessHostingFeature)];
        foreach (var assembly in engine.Select(type => type.Assembly).Distinct())
        {
            AssertNoReferences(assembly, "Elsa.Expressions.JavaScript");
            Assert.DoesNotContain(assembly.GetTypes(), type => type.Name is "JintNativeScripts" or "ScopedScripts" or "InvocationScripts");
        }
        AssertNoReferences(typeof(Elsa.Activities.Scripting.ActivitiesScriptingFeature).Assembly, "Kernel.Native");
    }

    [Fact]
    public void NativeKernelHasNoActivityTypeCatalog()
    {
        var native = typeof(Kernel.Native.NativeExecutionModel).Assembly;
        Assert.DoesNotContain(native.GetTypes(), type => type.FullName is
            "Kernel.Native.NativeActivityCatalog" or "Kernel.Native.NativeActivityUnsupportedException");
    }

    [Fact]
    public void KernelMapperDoesNotShipPrototypeActivityShapeRules()
    {
        var kernel = typeof(Elsa.Workflows.Runtime.KernelHost.NativeExecutableMapper).Assembly;
        Assert.DoesNotContain(kernel.GetTypes(), type => type.FullName is
            "Elsa.Workflows.Runtime.KernelHost.NativeActivityShape" or
            "Elsa.Workflows.Runtime.KernelHost.InputRule" or
            "Elsa.Workflows.Runtime.KernelHost.AbsentDefault" or
            "Elsa.Workflows.Runtime.KernelHost.ResultProjection");
        var bridge = kernel.GetType("Elsa.Workflows.Runtime.KernelHost.LegacyActivitySource+LegacyActivityBridge");
        Assert.Null(bridge?.GetProperty("NativeTwin"));
        Assert.Null(bridge?.GetProperty("PrototypeShape"));
    }

    [Fact]
    public void KernelLeafInvocationDoesNotResolveImplementationsFromClrAliases()
    {
        var kernel = typeof(Elsa.Workflows.Runtime.KernelHost.NativeExecutableMapper).Assembly;
        var invocation = kernel.GetType("Elsa.Workflows.Runtime.KernelHost.RegisteredLeafInvocation", throwOnError: true)!;
        Assert.Empty(Assert.Single(invocation.GetConstructors()).GetParameters());
        Assert.Null(typeof(Elsa.Workflows.Runtime.KernelHost.KernelHostCapabilities).GetProperty("HostedActivities",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic));
    }

    [Fact]
    public void KernelMapperDoesNotNamePrototypeDispatchOrDecisionMetadata()
    {
        var values = ReadAssemblyStrings(typeof(Elsa.Workflows.Runtime.KernelHost.NativeExecutableMapper).Assembly);
        Assert.DoesNotContain("Elsa.DispatchWorkflow.PinnedTarget", values);
        Assert.DoesNotContain("CancelChildOnParentCancellation", values);
        Assert.DoesNotContain("Elsa.EvaluateDecision", values);
        Assert.DoesNotContain("decisions.artifact.v1", values);
        Assert.DoesNotContain("decisions.artifact.v2", values);
    }

    [Fact]
    public void KernelPackagesDoNotNameRegisteredActivities()
    {
        Assembly[] engine =
        [
            typeof(WorkflowExecutable).Assembly,
            typeof(Kernel.Native.Transition).Assembly,
            typeof(Kernel.Native.NativeExecutionModel).Assembly,
            typeof(Kernel.WorkflowActor.WorkflowActor).Assembly,
            typeof(Kernel.Graph.FlowchartEngines).Assembly,
            typeof(Elsa.Workflows.Runtime.KernelHost.KernelServing).Assembly,
            typeof(WorkflowsRuntimeKernelInProcessHostingFeature).Assembly,
            typeof(WorkflowsRuntimeKernelRetainedApiFeature).Assembly,
            typeof(WorkflowsRuntimeKernelHostingFeature).Assembly,
            typeof(Elsa.Workflows.Runtime.Scheduling.WorkflowsRuntimePreparedStandaloneRecurringTriggersFeature).Assembly,
            typeof(Elsa.Workflows.Runtime.ActivationChannels.WorkflowsActivationChannelsFeature).Assembly,
            typeof(Kernel.Durable.WorkerOptions).Assembly,
            typeof(Kernel.EntityFramework.EfStore).Assembly,
            typeof(Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.ActorFoundationDbContext).Assembly,
            typeof(Kernel.Runtime.PartitionRuntime).Assembly,
            typeof(Kernel.Runtime.Hosting.RuntimeNode).Assembly,
            typeof(Kernel.Foundation.Sqlite.SqliteEmbeddedFoundation).Assembly,
            typeof(Kernel.Foundation.Postgres.PostgresPreviewFoundation).Assembly,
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
            new Elsa.Activities.Http.KernelActivitiesHttpFeature(),
            new Elsa.Activities.Primitives.ActivitiesPrimitivesFeature(),
            new Elsa.Activities.Scheduling.KernelActivitiesSchedulingFeature(),
            new Elsa.Activities.Scripting.ActivitiesScriptingFeature(),
            new Elsa.Activities.Sequence.ActivitiesSequenceFeature(),
            new Elsa.Decisions.Workflows.Actor.ActorDecisionsWorkflowsFeature(),
            new Elsa.UserTasks.UserTasksRuntimeFeature()
        ];
        var services = new ServiceCollection();
        foreach (var module in modules)
            module.ConfigureServices(services);
        new Elsa.Workflows.Runtime.KernelHost.WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Elsa.Activities.IActivityRegistry>();
        var activityKeys = registry.All.Select(registration => registration.Descriptor.Type).ToHashSet(StringComparer.Ordinal);
        Assert.Contains(Elsa.UserTasks.CreateUserTask.ActivityType, activityKeys);

        // Keep the original Event and scheduling coverage even if those modules leave this fixture.
        activityKeys.UnionWith([
            "Elsa.Event", "Elsa.Timer", "Elsa.Cron", "Elsa.Delay",
            "Kernel.Native.Event", "Kernel.Native.Timer", "Kernel.Native.Cron", "Kernel.Native.Delay"
        ]);

        // Keep checking these CLR identities after the declarations leave the legacy registry.
        activityKeys.UnionWith([
            typeof(Elsa.Activities.Compensation.Activities.CompensationScope).FullName!,
            typeof(Elsa.Activities.Compensation.Activities.Compensate).FullName!,
            typeof(Elsa.Activities.Compensation.Activities.Confirm).FullName!
        ]);

        foreach (var declaration in scope.ServiceProvider.GetServices<RuntimeActivityRegistration>())
            activityKeys.UnionWith(new[] { declaration.ActivityType.FullName, declaration.PersistedFrameType,
                Elsa.Activities.CompositeStructureCompatibility.LegacyFrameType(declaration.ActivityType) }.OfType<string>());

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
    public void NativeKernelShipsOnlyTheFourWaitsAndFiveEffects()
    {
        var assemblies = new[] { typeof(Kernel.Native.Trigger).Assembly, typeof(Kernel.Native.NativeExecutionModel).Assembly }.Distinct();
        var types = assemblies.SelectMany(assembly => assembly.GetTypes()).ToArray();

        Assert.Equal(new[] { "ChildTrigger", "KeyTrigger", "RegisteredWorkTrigger", "TimerTrigger" },
            types.Where(type => type.IsSubclassOf(typeof(Kernel.Native.Trigger)))
                .Select(type => type.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "DetachedRegisteredWorkEffect", "DispatchEffect", "ExitEffect", "PublishKeyEffect", "RegisteredResponseEffect" },
            types.Where(type => type.IsSubclassOf(typeof(Kernel.Native.Effect)))
                .Select(type => type.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(types, type => type.FullName is "Kernel.Native.SendEmail" or "Kernel.Native.NativeOutbound");
    }

    [Fact]
    public void ActorKernelModules_DoNotReferenceTheClassicRunner()
    {
        foreach (var module in new[] { typeof(WorkflowsRuntimeKernelRetainedApiFeature), typeof(WorkflowsRuntimeKernelInProcessHostingFeature) })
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

    [Fact]
    public void RetainedAttention_DoesNotReferenceClassicRuntime()
    {
        var assembly = typeof(WorkflowsRuntimeRetainedAttentionFeature).Assembly;
        Assert.Equal("Elsa.Workflows.Runtime.Attention", assembly.GetName().Name);
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), reference => reference.Name == "Elsa.Workflows.Runtime");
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
