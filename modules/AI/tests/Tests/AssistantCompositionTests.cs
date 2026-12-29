using CShells;
using CShells.Configuration;
using CShells.DependencyInjection;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.AI.Anthropic;
using Elsa.AI.Api;
using Elsa.AI.Audit;
using Elsa.AI.Core;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Feedback;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Storage;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Elsa.AI.GitHubCopilot;
using Elsa.AI.Policy;
using Elsa.AI.Proposals;
using Elsa.AI.Sessions;
using Elsa.AI.Storage;
using Elsa.AI.Tools;
using Elsa.AI.Turns;
using Elsa.AI.Workflows;
using Elsa.Api.Capabilities;
using Elsa.Events;
using Elsa.Events.Core.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.AI.Tests;

public sealed class AssistantCompositionTests
{
    private const string ShellName = "assistant-composition";
    private const string DefaultFeatureId = "Assistant";

    private static readonly Type[] DefaultContracts =
    [
        typeof(IAssistantPolicyEvaluator),
        typeof(IAssistantContextSanitizer),
        typeof(IAssistantContextCollector),
        typeof(IAssistantCapabilityCatalog),
        typeof(IAssistantSessionService),
        typeof(IAssistantProposalService),
        typeof(IAssistantActionProposalExecutor),
        typeof(IAssistantAuditSink),
        typeof(IAssistantAuditReader),
        typeof(IAssistantFeedbackService),
        typeof(IAssistantToolRegistry),
        typeof(IAssistantTurnRegistry),
        typeof(IAssistantTurnStateStore),
        typeof(IAssistantToolInvoker),
        typeof(IAssistantStreamingService),
        typeof(IAssistantProviderRegistry),
        typeof(IAssistantSessionPolicyService)
    ];

    [Theory]
    [InlineData(typeof(AssistantApiFeature))]
    [InlineData(typeof(AssistantWorkflowsFeature))]
    [InlineData(typeof(AssistantGitHubCopilotFeature))]
    [InlineData(typeof(AssistantAnthropicFeature))]
    public async Task A_leaf_discovers_and_activates_its_default_feature_through_the_type_dependency(Type leaf)
    {
        // Only the leaf and Events assemblies are supplied. The default assistant assembly must be
        // discovered through the leaf's Type dependency, as must the API capability feature for
        // the API leaf. Dependencies are not explicitly enabled.
        await using var root = BuildRoot([leaf]);
        var shell = await root.GetRequiredService<IShellRegistry>().GetOrActivateAsync(ShellName);
        await using var scope = shell.BeginScope();
        var services = scope.ServiceProvider;

        var descriptor = Assert.Single(services.GetRequiredService<IReadOnlyCollection<ShellFeatureDescriptor>>(),
            feature => feature.Id == DefaultFeatureId);
        Assert.Equal(typeof(AssistantFeature), descriptor.StartupType);

        var enabled = services.GetRequiredService<ShellSettings>().EnabledFeatures.ToArray();
        Assert.Contains(DefaultFeatureId, enabled);
        Assert.Contains("Events", enabled);
        Assert.True(Array.IndexOf(enabled, "Events") < Array.IndexOf(enabled, DefaultFeatureId));
        Assert.True(Array.IndexOf(enabled, DefaultFeatureId) < Array.IndexOf(enabled, ShellBuilder.ResolveFeatureName(leaf)));

        if (leaf == typeof(AssistantApiFeature))
        {
            var capabilities = Assert.Single(services.GetRequiredService<IReadOnlyCollection<ShellFeatureDescriptor>>(),
                feature => feature.Id == "ApiCapabilities");
            Assert.Equal(typeof(ApiCapabilitiesFeature), capabilities.StartupType);
            Assert.Contains("ApiCapabilities", enabled);
            Assert.True(Array.IndexOf(enabled, "ApiCapabilities") < Array.IndexOf(enabled, ShellBuilder.ResolveFeatureName(leaf)));
        }

        AssertSingleDefaults(services);
        Assert.NotNull(services.GetRequiredService<IInlineEventPublisher>());
    }

    [Fact]
    public async Task Missing_events_discovery_refuses_shell_activation_with_the_named_dependency()
    {
        await using var root = BuildRoot([typeof(AssistantWorkflowsFeature)], includeEvents: false);

        var failure = await Assert.ThrowsAnyAsync<Exception>(() =>
            root.GetRequiredService<IShellRegistry>().GetOrActivateAsync(ShellName));

        var missing = Assert.Single(ExceptionChain(failure).OfType<FeatureNotFoundException>());
        Assert.Equal("Events", missing.FeatureName);
        Assert.Equal(DefaultFeatureId, missing.DependentFeatureName);
    }

    [Theory]
    [InlineData(typeof(AssistantGitHubCopilotFeature))]
    [InlineData(typeof(AssistantAnthropicFeature))]
    public async Task Explicit_base_and_shared_leaves_keep_one_default_and_one_aggregator_per_event(Type providerFeature)
    {
        await using var root = BuildRoot(
            [typeof(AssistantApiFeature), typeof(AssistantWorkflowsFeature), providerFeature],
            includeBase: true);
        var shell = await root.GetRequiredService<IShellRegistry>().GetOrActivateAsync(ShellName);
        await using var scope = shell.BeginScope();
        var services = scope.ServiceProvider;

        AssertSingleDefaults(services);
        Assert.Single(services.GetServices<IAssistantProvider>());
        Assert.NotNull(services.GetRequiredService<IAssistantProviderRegistry>().Active);
        AssertSingleContributionHandlers(services);
    }

    [Fact]
    public async Task Both_provider_leaves_preserve_single_defaults_and_refuse_the_provider_conflict()
    {
        await using var root = BuildRoot(
            [typeof(AssistantApiFeature), typeof(AssistantWorkflowsFeature),
                typeof(AssistantGitHubCopilotFeature), typeof(AssistantAnthropicFeature)],
            includeBase: true);
        var shell = await root.GetRequiredService<IShellRegistry>().GetOrActivateAsync(ShellName);
        await using var scope = shell.BeginScope();
        var services = scope.ServiceProvider;

        // Provider alternatives cannot form one active harness. All independent generic defaults
        // still resolve once; the registry and its streaming consumer must report the real conflict.
        AssertSingleDefaults(services, hasProviderConflict: true);
        Assert.Equal(2, services.GetServices<IAssistantProvider>().Count());
        var failure = Assert.Throws<AssistantHarnessConflictException>(() =>
            services.GetRequiredService<IAssistantProviderRegistry>());
        Assert.Equal(2, failure.ProviderIds.Count);
        Assert.Throws<AssistantHarnessConflictException>(() => services.GetRequiredService<IAssistantStreamingService>());
        AssertSingleContributionHandlers(services);
    }

    // ---- #3440 T019: participating and unsupported lifecycle replacements in the package-composed shell ----

    [Fact]
    public async Task A_participating_registry_and_pause_store_replacement_keeps_the_composed_owner_supported_and_governing()
    {
        await using var root = BuildRoot([typeof(ParticipatingReplacementProbeFeature)]);
        var shell = await root.GetRequiredService<IShellRegistry>().GetOrActivateAsync(ShellName);
        await using var scope = shell.BeginScope();
        var services = scope.ServiceProvider;
        var registry = Assert.IsType<CountingTurnRegistry>(Assert.Single(services.GetServices<IAssistantTurnRegistry>()));
        var store = Assert.IsType<CountingTurnStateStore>(Assert.Single(services.GetServices<IAssistantTurnStateStore>()));
        var tool = services.GetRequiredService<ApplyChangeTool>();
        var policy = services.GetRequiredService<IAssistantSessionPolicyService>();
        Assert.IsType<DefaultAssistantSessionPolicyService>(policy);
        var sessions = services.GetRequiredService<IAssistantSessionService>();
        var streaming = services.GetRequiredService<IAssistantStreamingService>();
        var proposals = services.GetRequiredService<IAssistantProposalService>();
        var session = await sessions.CreateAsync(new("tenant-1", "actor-1", "conversation-1", DeterministicAssistantProvider.Id, "explain", null,
            AssistantPolicy.Default, new Dictionary<string, string>()));
        Assert.Equal(AssistantSessionPolicyOutcome.Succeeded, (await policy.GetAsync(session.Id, session.ActorId, session.TenantId)).Outcome);

        await sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "mutate the resource", AssistantMessageStatus.Pending, null, [], []));
        Assert.Equal(AssistantSessionPolicyOutcome.Busy, (await ChangeAsync(policy, session, AssistantAutonomyMode.FullAuto, 1)).Outcome);
        var first = await Collect(streaming.StreamAsync(session.Id));
        var proposal = Assert.IsType<AssistantActionProposal>(Assert.Single(first, x => x.Kind == AssistantStreamEventKind.ProposalCreated).Payload);
        // The replacements carried the lease and the retained pause; the owner's claims still govern policy.
        Assert.Equal((1, 1), (registry.Registers, registry.Unregisters));
        Assert.Equal(1, store.Saves);
        Assert.NotNull(await store.FindAsync(session.Id));
        Assert.Equal(AssistantSessionPolicyOutcome.Busy, (await ChangeAsync(policy, session, AssistantAutonomyMode.FullAuto, 1)).Outcome);
        Assert.True((await proposals.ApproveAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Succeeded);
        Assert.True((await proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Value!.Executed);
        Assert.Equal(AssistantSessionPolicyOutcome.Busy, (await ChangeAsync(policy, session, AssistantAutonomyMode.FullAuto, 1)).Outcome);

        Assert.Equal(AssistantStreamEventKind.Completed, (await Collect(streaming.StreamAsync(session.Id)))[^1].Kind);
        Assert.Null(await store.FindAsync(session.Id));
        Assert.Equal((2, 2), (registry.Registers, registry.Unregisters));
        var changed = await ChangeAsync(policy, session, AssistantAutonomyMode.FullAuto, 1);
        Assert.Equal(AssistantSessionPolicyOutcome.Succeeded, changed.Outcome);
        Assert.Equal(2, changed.State!.Revision);

        // The acknowledged FullAuto revision governs the next turn through the same replacements.
        await sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "mutate the resource again", AssistantMessageStatus.Pending, null, [], []));
        var automatic = await Collect(streaming.StreamAsync(session.Id));
        Assert.Equal(AssistantStreamEventKind.Completed, automatic[^1].Kind);
        Assert.DoesNotContain(automatic, x => x.Kind == AssistantStreamEventKind.ProposalCreated);
        Assert.Equal(2, tool.Invocations);
        Assert.Equal(1, store.Saves);
        Assert.Equal(AssistantSessionPolicyOutcome.Succeeded, (await ChangeAsync(policy, session, AssistantAutonomyMode.Manual, 2)).Outcome);
    }

    [Theory]
    [InlineData(typeof(ForwardingSessionReplacementProbeFeature), typeof(IAssistantSessionService))]
    [InlineData(typeof(ForwardingOrchestratorReplacementProbeFeature), typeof(IAssistantStreamingService))]
    [InlineData(typeof(ForwardingInvokerReplacementProbeFeature), typeof(IAssistantToolInvoker))]
    [InlineData(typeof(ForwardingProposalReplacementProbeFeature), typeof(IAssistantProposalService))]
    [InlineData(typeof(CustomInvokerReplacementProbeFeature), typeof(IAssistantToolInvoker))]
    [InlineData(typeof(AdditiveInvokerProbeFeature), typeof(IAssistantToolInvoker))]
    public async Task A_non_participating_lifecycle_replacement_in_the_composed_shell_is_unsupported_without_shadow_state(Type feature, Type contract)
    {
        await using var root = BuildRoot([feature]);
        var shell = await root.GetRequiredService<IShellRegistry>().GetOrActivateAsync(ShellName);
        await using var scope = shell.BeginScope();
        var services = scope.ServiceProvider;
        var resolved = services.GetRequiredService(contract);
        // The installed replacement is what every consumer resolves; no default participant stands in for it.
        Assert.IsNotAssignableFrom<IAssistantSessionPolicyParticipant>(resolved);
        Assert.Same(resolved, services.GetServices(contract).Last());
        Assert.Equal(feature == typeof(AdditiveInvokerProbeFeature) ? 2 : 1, services.GetServices(contract).Count());
        var policy = services.GetRequiredService<IAssistantSessionPolicyService>();
        var sessions = services.GetRequiredService<IAssistantSessionService>();
        var session = await sessions.CreateAsync(new("tenant-1", "actor-1", "conversation-1", DeterministicAssistantProvider.Id, "explain", null,
            AssistantPolicy.Default, new Dictionary<string, string>()));

        // Existing behavior is otherwise unchanged: the prompt is accepted and its turn completes.
        await sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "hello", AssistantMessageStatus.Pending, null, [], []));
        Assert.Equal(AssistantStreamEventKind.Completed, (await Collect(services.GetRequiredService<IAssistantStreamingService>().StreamAsync(session.Id)))[^1].Kind);

        var readback = await policy.GetAsync(session.Id, session.ActorId, session.TenantId);
        var refused = await ChangeAsync(policy, session, AssistantAutonomyMode.FullAuto, 1);
        Assert.Equal(AssistantSessionPolicyOutcome.Unsupported, readback.Outcome);
        Assert.Null(readback.State);
        Assert.Equal(AssistantSessionPolicyOutcome.Unsupported, refused.Outcome);
        Assert.Null(refused.State);
        var stored = (await sessions.FindAsync(session.Id))!;
        Assert.Equal(AssistantAutonomyMode.AutoReadOnly, stored.Policy.AutonomyMode);
        Assert.Equal(1, stored.PolicyRevision);
        // A new scope resolves the same refusal; nothing was recorded for a later supported read to expose.
        await using var later = shell.BeginScope();
        Assert.Equal(AssistantSessionPolicyOutcome.Unsupported,
            (await later.ServiceProvider.GetRequiredService<IAssistantSessionPolicyService>().GetAsync(session.Id, session.ActorId, session.TenantId)).Outcome);
    }

    // ---- #3441 T004: the record store and the audit trio are single replacement contracts ----

    [Fact]
    public async Task The_default_feature_registers_one_round_tripping_record_store_behind_the_owner()
    {
        await using var root = BuildRoot([typeof(AssistantApiFeature)]);
        var shell = await root.GetRequiredService<IShellRegistry>().GetOrActivateAsync(ShellName);
        await using var scope = shell.BeginScope();
        var services = scope.ServiceProvider;

        var store = Assert.IsType<InMemoryAssistantSessionRecordStore>(Assert.Single(services.GetServices<IAssistantSessionRecordStore>()));
        Assert.True(store.SupportsFencing);
        var session = await services.GetRequiredService<IAssistantSessionService>().CreateAsync(new("tenant-1", "actor-1", "conversation-1",
            DeterministicAssistantProvider.Id, "explain", null, AssistantPolicy.Default, new Dictionary<string, string>()));
        var recorded = (await store.LoadAsync(session.Id))!;
        Assert.NotSame(session, recorded.Session);
        Assert.Equal(session.Id, recorded.Session.Id);
    }

    [Theory]
    [InlineData(typeof(DuplicateRecordStoreProbeFeature), typeof(IAssistantSessionRecordStore))]
    [InlineData(typeof(DuplicateAuditSinkProbeFeature), typeof(IAssistantAuditSink))]
    [InlineData(typeof(DuplicateAuditReaderProbeFeature), typeof(IAssistantAuditReader))]
    [InlineData(typeof(DuplicateAuditOwnershipProbeFeature), typeof(IAssistantAuditOwnership))]
    public async Task A_second_record_store_or_audit_registration_aborts_shell_activation_with_a_replacement_diagnostic(Type feature, Type contract)
    {
        await using var root = BuildRoot([feature]);

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => root.GetRequiredService<IShellRegistry>().GetOrActivateAsync(ShellName));

        var diagnostic = string.Join(" ", ExceptionChain(failure).Select(x => x.Message));
        Assert.Contains(contract.FullName!, diagnostic);
        Assert.Contains("at most one registration", diagnostic);
        Assert.Contains("services.SelectAssistant", diagnostic);
    }

    [Theory]
    [InlineData(typeof(IAssistantSessionRecordStore))]
    [InlineData(typeof(IAssistantAuditSink))]
    [InlineData(typeof(IAssistantAuditReader))]
    [InlineData(typeof(IAssistantAuditOwnership))]
    [InlineData(typeof(IAssistantRecoverySupport))]
    public void A_second_record_store_or_audit_registration_refuses_the_default_lifecycle_services(Type contract)
    {
        using var root = AssistantTestServices.Create(services => AddSecond(services, contract));
        using var scope = root.CreateScope();

        var failure = Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IAssistantProposalService>());

        Assert.Contains(contract.FullName!, failure.Message);
        Assert.Contains("at most one registration", failure.Message);
    }

    [Fact]
    public async Task Replacing_the_record_store_and_the_audit_trio_keeps_one_of_each_and_a_supported_owner()
    {
        var store = new InMemoryAssistantSessionRecordStore();
        var audit = new InMemoryAssistantAuditStore();
        using var root = AssistantTestServices.Create(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IAssistantSessionRecordStore>(store));
            services.Replace(ServiceDescriptor.Singleton<IAssistantAuditSink>(audit));
            services.Replace(ServiceDescriptor.Singleton<IAssistantAuditReader>(audit));
            services.Replace(ServiceDescriptor.Singleton<IAssistantAuditOwnership>(audit));
        });
        using var scope = root.CreateScope();
        var services = scope.ServiceProvider;
        foreach (var initializer in services.GetServices<IShellInitializer>())
            await initializer.InitializeAsync(CancellationToken.None);

        var session = await services.GetRequiredService<IAssistantSessionService>().CreateAsync(new("tenant-1", "actor-1", "conversation-1",
            DeterministicAssistantProvider.Id, "explain", null, AssistantPolicy.Default, new Dictionary<string, string>()));

        Assert.NotNull(await store.LoadAsync(session.Id));
        Assert.Single(await audit.ListAsync(session.Id));
        Assert.Equal(AssistantSessionPolicyOutcome.Succeeded,
            (await services.GetRequiredService<IAssistantSessionPolicyService>().GetAsync(session.Id, session.ActorId, session.TenantId)).Outcome);
    }

    private static void AddSecond(IServiceCollection services, Type contract)
    {
        if (contract == typeof(IAssistantSessionRecordStore)) services.AddSingleton<IAssistantSessionRecordStore>(_ => new InMemoryAssistantSessionRecordStore());
        else if (contract == typeof(IAssistantAuditSink)) services.AddSingleton<IAssistantAuditSink>(_ => new InMemoryAssistantAuditStore());
        else if (contract == typeof(IAssistantAuditReader)) services.AddSingleton<IAssistantAuditReader>(_ => new InMemoryAssistantAuditStore());
        else if (contract == typeof(IAssistantRecoverySupport)) services.AddScoped<IAssistantRecoverySupport, DefaultAssistantRecoverySupport>();
        else services.AddSingleton<IAssistantAuditOwnership>(_ => new InMemoryAssistantAuditStore());
    }

    public abstract class DuplicateRegistrationProbeFeature(Type contract) : IShellFeature
    {
        public void ConfigureServices(IServiceCollection services) => AddSecond(services, contract);
    }

    [ShellFeature("AssistantDuplicateRecordStoreProbe", DependsOn = new object[] { typeof(AssistantFeature) })]
    public sealed class DuplicateRecordStoreProbeFeature() : DuplicateRegistrationProbeFeature(typeof(IAssistantSessionRecordStore));

    [ShellFeature("AssistantDuplicateAuditSinkProbe", DependsOn = new object[] { typeof(AssistantFeature) })]
    public sealed class DuplicateAuditSinkProbeFeature() : DuplicateRegistrationProbeFeature(typeof(IAssistantAuditSink));

    [ShellFeature("AssistantDuplicateAuditReaderProbe", DependsOn = new object[] { typeof(AssistantFeature) })]
    public sealed class DuplicateAuditReaderProbeFeature() : DuplicateRegistrationProbeFeature(typeof(IAssistantAuditReader));

    [ShellFeature("AssistantDuplicateAuditOwnershipProbe", DependsOn = new object[] { typeof(AssistantFeature) })]
    public sealed class DuplicateAuditOwnershipProbeFeature() : DuplicateRegistrationProbeFeature(typeof(IAssistantAuditOwnership));

    private static Task<AssistantSessionPolicyResult> ChangeAsync(IAssistantSessionPolicyService policy, AssistantSession session, AssistantAutonomyMode mode, long expectedRevision)
        => policy.ChangeAutonomyAsync(new(session.Id, session.ActorId, session.TenantId, mode, expectedRevision));

    private static async Task<List<AssistantStreamEvent>> Collect(IAsyncEnumerable<AssistantStreamEvent> events)
    {
        var result = new List<AssistantStreamEvent>();
        await foreach (var item in events)
            result.Add(item);
        return result;
    }

    /// <summary>A replacement probe enabled after the default feature; it replaces with the documented services.Replace(...).</summary>
    public abstract class LifecycleReplacementProbeFeature : IShellFeature
    {
        public void ConfigureServices(IServiceCollection services)
        {
            services.Replace(ServiceDescriptor.Scoped<IAssistantToolAuthorizer, AllowTestAssistantToolAuthorizer>());
            services.AddSingleton<IAssistantProvider, DeterministicAssistantProvider>();
            services.AddSingleton<ApplyChangeTool>();
            services.AddSingleton<IAssistantTool>(sp => sp.GetRequiredService<ApplyChangeTool>());
            AssistantTestServices.AddToolResultSource(services);
            Replace(services);
        }

        protected abstract void Replace(IServiceCollection services);
    }

    [ShellFeature("AssistantParticipatingReplacementProbe", DependsOn = new object[] { typeof(AssistantFeature) })]
    public sealed class ParticipatingReplacementProbeFeature : LifecycleReplacementProbeFeature
    {
        protected override void Replace(IServiceCollection services)
        {
            services.Replace(ServiceDescriptor.Singleton<IAssistantTurnRegistry>(_ => new CountingTurnRegistry(new AssistantTurnRegistry())));
            services.Replace(ServiceDescriptor.Singleton<IAssistantTurnStateStore>(_ => new CountingTurnStateStore(new InMemoryAssistantTurnStateStore())));
        }
    }

    [ShellFeature("AssistantForwardingSessionReplacementProbe", DependsOn = new object[] { typeof(AssistantFeature) })]
    public sealed class ForwardingSessionReplacementProbeFeature : LifecycleReplacementProbeFeature
    {
        protected override void Replace(IServiceCollection services) => services.Replace(ServiceDescriptor.Singleton<IAssistantSessionService>(sp =>
            new AssistantSessionPolicyTests.ForwardingSessions(new InMemoryAssistantSessionService(sp.GetRequiredService<IAssistantAuditSink>(), sp.GetRequiredService<TimeProvider>()))));
    }

    [ShellFeature("AssistantForwardingOrchestratorReplacementProbe", DependsOn = new object[] { typeof(AssistantFeature) })]
    public sealed class ForwardingOrchestratorReplacementProbeFeature : LifecycleReplacementProbeFeature
    {
        protected override void Replace(IServiceCollection services) => services.Replace(ServiceDescriptor.Scoped<IAssistantStreamingService>(sp =>
            new AssistantSessionPolicyTests.ForwardingStreaming(ActivatorUtilities.CreateInstance<DefaultAssistantTurnOrchestrator>(sp))));
    }

    [ShellFeature("AssistantForwardingInvokerReplacementProbe", DependsOn = new object[] { typeof(AssistantFeature) })]
    public sealed class ForwardingInvokerReplacementProbeFeature : LifecycleReplacementProbeFeature
    {
        protected override void Replace(IServiceCollection services) => services.Replace(ServiceDescriptor.Scoped<IAssistantToolInvoker>(sp =>
            new AssistantSessionPolicyTests.ForwardingInvoker(ActivatorUtilities.CreateInstance<DefaultAssistantToolInvoker>(sp))));
    }

    [ShellFeature("AssistantForwardingProposalReplacementProbe", DependsOn = new object[] { typeof(AssistantFeature) })]
    public sealed class ForwardingProposalReplacementProbeFeature : LifecycleReplacementProbeFeature
    {
        protected override void Replace(IServiceCollection services) => services.Replace(ServiceDescriptor.Scoped<IAssistantProposalService>(sp =>
            new AssistantSessionPolicyTests.ForwardingProposals(ActivatorUtilities.CreateInstance<InMemoryAssistantProposalService>(sp))));
    }

    [ShellFeature("AssistantCustomInvokerReplacementProbe", DependsOn = new object[] { typeof(AssistantFeature) })]
    public sealed class CustomInvokerReplacementProbeFeature : LifecycleReplacementProbeFeature
    {
        protected override void Replace(IServiceCollection services) => services.Replace(ServiceDescriptor.Scoped<IAssistantToolInvoker>(_ => new AssistantTestToolInvoker()));
    }

    /// <summary>An undocumented additive registration: the last registration wins everywhere, so it cannot participate either.</summary>
    [ShellFeature("AssistantAdditiveInvokerProbe", DependsOn = new object[] { typeof(AssistantFeature) })]
    public sealed class AdditiveInvokerProbeFeature : LifecycleReplacementProbeFeature
    {
        protected override void Replace(IServiceCollection services) => services.AddScoped<IAssistantToolInvoker>(sp =>
            new AssistantSessionPolicyTests.ForwardingInvoker(ActivatorUtilities.CreateInstance<DefaultAssistantToolInvoker>(sp)));
    }

    internal sealed class CountingTurnRegistry(AssistantTurnRegistry inner) : IAssistantTurnRegistry
    {
        private int _registers;
        private int _unregisters;
        public int Registers => Volatile.Read(ref _registers);
        public int Unregisters => Volatile.Read(ref _unregisters);

        public CancellationToken Register(string sessionId, string turnId)
        {
            var token = inner.Register(sessionId, turnId);
            Interlocked.Increment(ref _registers);
            return token;
        }

        public bool Cancel(string sessionId, string turnId) => inner.Cancel(sessionId, turnId);

        public void Unregister(string sessionId, string turnId)
        {
            inner.Unregister(sessionId, turnId);
            Interlocked.Increment(ref _unregisters);
        }

        public bool IsActive(string sessionId) => inner.IsActive(sessionId);
    }

    internal sealed class CountingTurnStateStore(InMemoryAssistantTurnStateStore inner) : IAssistantTurnStateStore
    {
        private int _saves;
        public int Saves => Volatile.Read(ref _saves);

        public async Task SaveAsync(AssistantPausedTurn state, CancellationToken cancellationToken = default)
        {
            await inner.SaveAsync(state, cancellationToken);
            Interlocked.Increment(ref _saves);
        }

        public Task<AssistantPausedTurn?> FindAsync(string sessionId, CancellationToken cancellationToken = default) => inner.FindAsync(sessionId, cancellationToken);
        public Task RemoveAsync(string sessionId, CancellationToken cancellationToken = default) => inner.RemoveAsync(sessionId, cancellationToken);
    }

    private static void AssertSingleDefaults(IServiceProvider services, bool hasProviderConflict = false)
    {
        foreach (var contract in DefaultContracts)
        {
            if (hasProviderConflict && (contract == typeof(IAssistantProviderRegistry) || contract == typeof(IAssistantStreamingService)))
                continue;

            Assert.NotNull(Assert.Single(services.GetServices(contract)));
        }
    }

    private static void AssertSingleContributionHandlers(IServiceProvider services)
    {
        Assert.Single(services.GetServices<IEventHandler<AssistantContextCollecting>>());
        Assert.Single(services.GetServices<IEventHandler<AssistantCapabilitiesCollecting>>());
        Assert.Single(services.GetServices<IEventHandler<AssistantToolsCollecting>>());

        var handlers = services.GetServices<IEventHandler>().Select(handler => handler.GetType()).ToArray();
        Assert.Equal(handlers.Length, handlers.Distinct().Count());
    }

    private static ServiceProvider BuildRoot(Type[] leaves, bool includeEvents = true, bool includeBase = false)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        var assemblies = leaves.Select(feature => feature.Assembly).Distinct().ToList();
        if (includeEvents)
            assemblies.Add(typeof(EventsFeature).Assembly);

        services.AddCShells(builder => builder
            .WithAssemblies(assemblies.ToArray())
            .AddShell(ShellName, shell =>
            {
                if (includeBase)
                    shell.WithFeature<AssistantFeature>();
                foreach (var leaf in leaves)
                    shell.WithFeature(leaf);
            }));
        return services.BuildServiceProvider();
    }

    private static IEnumerable<Exception> ExceptionChain(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
            yield return exception;
    }
}
