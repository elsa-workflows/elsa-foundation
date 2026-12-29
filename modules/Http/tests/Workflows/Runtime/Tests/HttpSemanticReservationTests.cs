using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Events;
using Elsa.Http.Core.Routing;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore.SchemaFinalization;
using Elsa.Persistence.Schema.SchemaFinalization;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Elsa.Workflows.Runtime.Http.Tests;

public sealed class HttpSemanticReservationTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly TriggerScope Scope = new(new("semantic-http"), "tenant");

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Native_resources_cannot_reserve_equivalent_routes_in_either_creation_order(bool reverse)
    {
        await using var fixture = await Fixture.CreateAsync(); using var operation = fixture.Open(); var services = operation.ServiceProvider;
        var first = reverse ? "orders/{orderId}" : "orders/{id}"; var second = reverse ? "orders/{id}" : "orders/{orderId}";
        await Put(services, "first", first);
        var failure = await Assert.ThrowsAsync<TriggerOperationException>(() => Put(services, "second", second));
        Assert.Equal("route-conflict", failure.Code);
        Assert.Single((await services.GetRequiredService<IStandaloneTriggerStore>().ListAsync(Scope, new())).Items);
        Assert.Null(await services.GetRequiredService<IStandaloneTriggerStore>().FindMutationAsync(Scope, "operator", "second:1"));
        Assert.Single((await services.GetRequiredService<IRuntimeIngressReservationReader>().ListInScopeAsync(Scope.Persistence,
            new(HttpEndpointRouting.StimulusType))).Items);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Native_publication_and_resource_protect_the_same_semantic_namespace_in_both_orders(bool publicationFirst)
    {
        await using var fixture = await Fixture.CreateAsync(); using var operation = fixture.Open(); var services = operation.ServiceProvider;
        if (publicationFirst)
        {
            Assert.True((await Publish(services, "definition", "first", "orders/{id}")).Succeeded);
            Assert.Equal("route-conflict", (await Assert.ThrowsAsync<TriggerOperationException>(() => Put(services, "resource", "orders/{orderId}"))).Code);
            Assert.Null(await services.GetRequiredService<IStandaloneTriggerStore>().FindAsync(Scope, "resource"));
        }
        else
        {
            await Put(services, "resource", "orders/{orderId}");
            var refused = await Publish(services, "definition", "first", "orders/{id}");
            Assert.False(refused.Succeeded); Assert.Contains("equivalent endpoint", refused.Diagnostic ?? "");
            Assert.Null((await services.GetRequiredService<IWorkflowActivationAuthority>().FindAsync("definition", "Published"))?.ActiveActivationId);
        }
        Assert.Single((await services.GetRequiredService<IRuntimeIngressReservationReader>().ListInScopeAsync(Scope.Persistence,
            new(HttpEndpointRouting.StimulusType))).Items);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Native_prepared_legacy_FanOut_HTTP_candidate_shares_semantic_ownership(bool publicationFirst)
    {
        await using var fixture = await Fixture.CreateAsync(); using var operation = fixture.Open(); var services = operation.ServiceProvider;
        if (publicationFirst)
        {
            Assert.True((await Publish(services, "legacy", "legacy", "orders/{legacy}", legacyFanOut: true)).Succeeded);
            Assert.Equal(TriggerCardinality.FanOut, Assert.Single(await services.GetRequiredService<IWorkflowTriggerBindingStore>()
                .ListAllByStimulusTypeAsync(HttpEndpointRouting.StimulusType)).Cardinality);
            Assert.Single((await services.GetRequiredService<IRuntimeIngressReservationReader>().ListInScopeAsync(Scope.Persistence,
                new(HttpEndpointRouting.StimulusType))).Items);
            Assert.Equal("route-conflict", (await Assert.ThrowsAsync<TriggerOperationException>(() => Put(services, "resource", "orders/{id}"))).Code);
        }
        else
        {
            await Put(services, "resource", "orders/{id}");
            var result = await Publish(services, "legacy", "legacy", "orders/{legacy}", legacyFanOut: true);
            Assert.False(result.Succeeded); Assert.Contains("equivalent endpoint", result.Diagnostic ?? "");
            Assert.Null((await services.GetRequiredService<IWorkflowActivationAuthority>().FindAsync("legacy", "Published"))?.ActiveActivationId);
        }
    }

    [Fact]
    public async Task Native_legacy_binding_without_reservation_or_explicit_cardinality_still_blocks_equivalent_ownership()
    {
        await using var fixture = await Fixture.CreateAsync(); using var operation = fixture.Open(); var services = operation.ServiceProvider;
        var metadata = Metadata("orders/{legacy}", null); // Legacy missing method is a wildcard; default cardinality is FanOut.
        var bindings = services.GetRequiredService<IWorkflowTriggerBindingStore>();
        await bindings.PrepareActivationAsync("legacy-activation", [new("legacy", "artifact", "definition", "1", "hash",
            "root", HttpEndpointRouting.StimulusType, Identity("orders/{legacy}", "legacy"), null, metadata, Now, "legacy-activation", "legacy-slot")]);
        await bindings.ActivateAsync("legacy-activation", null);
        Assert.Empty((await services.GetRequiredService<IRuntimeIngressReservationReader>().ListInScopeAsync(Scope.Persistence,
            new(HttpEndpointRouting.StimulusType))).Items);
        Assert.Equal("route-conflict", (await Assert.ThrowsAsync<TriggerOperationException>(() => Put(services, "resource", "orders/{id}"))).Code);
        Assert.Null(await services.GetRequiredService<IStandaloneTriggerStore>().FindAsync(Scope, "resource"));
    }

    [Fact]
    public async Task Native_same_owner_can_rename_parameters_while_different_methods_keep_distinct_owners()
    {
        await using var fixture = await Fixture.CreateAsync(); using var operation = fixture.Open(); var services = operation.ServiceProvider;
        await Put(services, "resource", "orders/{id}");
        await Put(services, "resource", "orders/{orderId}", revision: 2);
        await Put(services, "reader", "orders/{name}", "GET");
        var reservations = (await services.GetRequiredService<IRuntimeIngressReservationReader>().ListInScopeAsync(Scope.Persistence,
            new(HttpEndpointRouting.StimulusType))).Items;
        Assert.Equal(2, reservations.Count);
        Assert.DoesNotContain(reservations, item => item.Metadata[HttpEndpointRouting.TemplateMetadataKey] == "orders/{id}");
        Assert.Contains(reservations, item => item.OwnerId == "resource" && item.OwnerRevision == 2 &&
            item.Metadata[HttpEndpointRouting.TemplateMetadataKey] == "orders/{orderId}");
    }

    [Fact]
    public async Task Native_concurrent_equivalent_resource_commits_have_one_winner_and_one_receipt()
    {
        await using var fixture = await Fixture.CreateAsync(); var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> Attempt(string id, string route) => Task.Run(async () =>
        {
            using var operation = fixture.Open(); await start.Task;
            try { await Put(operation.ServiceProvider, id, route); return true; }
            catch (TriggerOperationException failure) when (failure.Code == "route-conflict") { return false; }
        });
        var first = Attempt("first", "orders/{id}"); var second = Attempt("second", "orders/{orderId}"); start.SetResult();
        var outcomes = await Task.WhenAll(first, second); Assert.Single(outcomes, item => item);
        using var verify = fixture.Open(); var store = verify.ServiceProvider.GetRequiredService<IStandaloneTriggerStore>();
        Assert.Single((await store.ListAsync(Scope, new())).Items);
        var receipts = new[] { await store.FindMutationAsync(Scope, "operator", "first:1"), await store.FindMutationAsync(Scope, "operator", "second:1") };
        Assert.Single(receipts, item => item is not null);
    }

    [Fact]
    public async Task Native_candidate_with_two_equivalent_templates_is_refused_before_any_slot_serves()
    {
        await using var fixture = await Fixture.CreateAsync(); using var operation = fixture.Open(); var services = operation.ServiceProvider;
        var result = await Publish(services, "definition", "ambiguous", "orders/{id}", alternativeRoute: "orders/{name}");
        Assert.False(result.Succeeded); Assert.Contains("ambiguous exclusive", result.Diagnostic ?? "");
        Assert.Null((await services.GetRequiredService<IWorkflowActivationAuthority>().FindAsync("definition", "Published"))?.ActiveActivationId);
        Assert.Empty(await services.GetRequiredService<IWorkflowTriggerBindingStore>().ListAllByStimulusTypeAsync(HttpEndpointRouting.StimulusType));
        Assert.Empty((await services.GetRequiredService<IRuntimeIngressReservationReader>().ListInScopeAsync(Scope.Persistence,
            new(HttpEndpointRouting.StimulusType))).Items);
    }

    [Fact]
    public async Task Native_same_publication_slot_can_rename_its_parameter_and_reconcile_the_old_claim()
    {
        await using var fixture = await Fixture.CreateAsync(); using var operation = fixture.Open(); var services = operation.ServiceProvider;
        var first = await Publish(services, "definition", "first", "orders/{id}"); Assert.True(first.Succeeded);
        var second = await Publish(services, "definition", "second", "orders/{name}", expectedRevision: first.Slot!.Revision);
        Assert.True(second.Succeeded, second.Diagnostic);
        var claim = Assert.Single((await services.GetRequiredService<IRuntimeIngressReservationReader>().ListInScopeAsync(Scope.Persistence,
            new(HttpEndpointRouting.StimulusType))).Items);
        Assert.Equal(first.Slot.SlotId, claim.OwnerId); Assert.Equal(second.Slot!.Revision, claim.OwnerRevision);
        Assert.Equal("orders/{name}", claim.Metadata[HttpEndpointRouting.TemplateMetadataKey]);
        Assert.Single(await services.GetRequiredService<IWorkflowTriggerBindingStore>().ListAllByStimulusTypeAsync(HttpEndpointRouting.StimulusType));
    }

    [Fact]
    public async Task Native_other_scope_is_excluded_before_decoding_its_malformed_legacy_binding_metadata()
    {
        await using var fixture = await Fixture.CreateAsync(); var other = new PersistenceScope("foreign-semantic-http");
        using (var foreign = fixture.Open(other))
        {
            Assert.True((await Publish(foreign.ServiceProvider, "foreign", "foreign", "orders/{id}")).Succeeded);
            var bindings = foreign.ServiceProvider.GetRequiredService<IWorkflowTriggerBindingStore>();
            var binding = Assert.Single(await bindings.ListAllByStimulusTypeAsync(HttpEndpointRouting.StimulusType));
            // Deliberate legacy corruption in another physical namespace must not be interpreted by this scope.
            await bindings.PrepareActivationAsync("foreign-malformed", [binding with
            {
                TriggerBindingId = "foreign-malformed", ActivationId = "foreign-malformed", Metadata = Metadata("orders/{", "POST")
            }]);
            await bindings.ActivateAsync("foreign-malformed", null);
        }
        using var operation = fixture.Open();
        await Put(operation.ServiceProvider, "resource", "orders/{name}");
        Assert.Single((await operation.ServiceProvider.GetRequiredService<IRuntimeIngressReservationReader>().ListInScopeAsync(Scope.Persistence,
            new(HttpEndpointRouting.StimulusType))).Items);
        using var verifyForeign = fixture.Open(other);
        Assert.Single((await verifyForeign.ServiceProvider.GetRequiredService<IRuntimeIngressReservationReader>().ListInScopeAsync(other,
            new(HttpEndpointRouting.StimulusType))).Items);
    }

    [Fact]
    public async Task Native_competing_publication_and_resource_leave_only_the_actual_winner()
    {
        await using var fixture = await Fixture.CreateAsync(); var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var publication = Task.Run(async () =>
        {
            using var operation = fixture.Open(); await start.Task;
            var result = await Publish(operation.ServiceProvider, "definition", "publication", "orders/{id}");
            if (!result.Succeeded) Assert.Contains("equivalent endpoint", result.Diagnostic ?? "");
            return result.Succeeded;
        });
        var resource = Task.Run(async () =>
        {
            using var operation = fixture.Open(); await start.Task;
            try { await Put(operation.ServiceProvider, "resource", "orders/{name}"); return true; }
            catch (TriggerOperationException error) when (error.Code == "route-conflict") { return false; }
        });
        start.SetResult();
        Assert.Single(await Task.WhenAll(publication, resource), accepted => accepted);
        using var verify = fixture.Open();
        var services = verify.ServiceProvider;
        var reservations = await services.GetRequiredService<IRuntimeIngressReservationReader>().ListInScopeAsync(Scope.Persistence,
            new(HttpEndpointRouting.StimulusType));
        var reservation = Assert.Single(reservations.Items);
        var slot = await services.GetRequiredService<IWorkflowActivationAuthority>().FindAsync("definition", "Published");
        var store = services.GetRequiredService<IStandaloneTriggerStore>();
        var stored = await store.FindAsync(Scope, "resource");
        var receipt = await store.FindMutationAsync(Scope, "operator", "resource:1");
        var publicationWon = await publication;
        Assert.Equal(publicationWon ? "publication" : null, slot?.ActiveActivationId);
        Assert.Equal(!publicationWon, stored is not null);
        Assert.Equal(!publicationWon, receipt is not null);
        Assert.Equal(publicationWon ? RuntimeIngressReservation.PublicationSlotOwner : RuntimeIngressReservation.StandaloneTriggerOwner,
            reservation.OwnerKind);
        Assert.Equal(publicationWon ? slot!.SlotId : "resource", reservation.OwnerId);
    }

    private static async Task Put(IServiceProvider services, string id, string route, string method = "POST", long revision = 1)
    {
        var resource = new StandaloneTrigger(id, "Orders", "http", 1, JsonSerializer.SerializeToElement(new
            { method, path = route, sourceAccess = "Anonymous", http = new { mode = "AsyncFanOut", admissionPolicy = "RequireAll" } }),
            revision, revision, 1, TriggerDesiredState.Paused, new(TriggerManagementKind.Studio), Now, Now, "creator", hasActivated: true, tenantId: Scope.TenantId);
        var store = services.GetRequiredService<ITriggerSourceResourceCommitStore>(); Assert.True(store.SupportsActivatedResources);
        await store.CommitAsync(Scope, new(id + ":" + revision, id + ":" + revision, "operator", revision == 1 ? null : revision - 1, resource, []) { ObservedTargets = [] },
            [new(HttpEndpointRouting.StimulusType, Identity(route, method), Metadata(route, method))]);
    }

    /// <summary>
    /// Brings a candidate with route claims to the switch: stores its reference retired, prepares the claims and moves
    /// the slot; a candidate the switch refuses is discarded. No shipped coordinator prepares route claims for a
    /// publication (the engine's prepares schedule claims only), so this proves what the switch and the stores do with
    /// them, not a path from a publish. The reference carries no tenant: a tenant other than the partition needs a
    /// protected source, which no shipped coordinator stamps, and the conflicts here are between owner kinds, which
    /// ignore the tenant.
    /// </summary>
    private static async Task<Publication> Publish(IServiceProvider services, string definition, string activation, string route, string? alternativeRoute = null, long expectedRevision = 0, bool legacyFanOut = false)
    {
        var artifactId = activation + "-artifact";
        var root = new ExecutableNode("root", "root", "test", "1", "test", JsonSerializer.SerializeToElement(new { }),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>());
        await services.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(new(new(artifactId, definition, activation, "1", "hash"), root, Now,
            new Dictionary<string, string>(), IncidentStrategyBuiltIns.FaultReference, new WorkflowExecutableInputContract(1, []), []));
        var slotId = WorkflowActivationSlotIdentity.Create(definition, "Published");
        var reference = new WorkflowExecutableSourceReference(WorkflowActivationReferenceIdentity.Create(activation), artifactId, "definition", activation, "1",
            definition, activation, "1", Now, Now, WorkflowExecutableReferenceScope.Published) { ActivationId = activation, SlotId = slotId };
        await services.GetRequiredService<IWorkflowExecutableSourceReferenceStore>().SaveAsync(reference.Retire(Now, WorkflowActivationSwitchRules.NotServingRetireReason));
        string[] routes = alternativeRoute is null ? [route] : [route, alternativeRoute];
        var claims = routes.Select(claimed =>
        {
            var hash = Identity(claimed, "POST");
            return new WorkflowTriggerBinding(WorkflowTriggerBinding.BuildId(activation, artifactId, "root", hash), artifactId, definition, "1", "hash",
                "root", HttpEndpointRouting.StimulusType, hash, null, Metadata(claimed, "POST"), Now, activation, slotId,
                legacyFanOut ? TriggerCardinality.FanOut : TriggerCardinality.Exclusive);
        }).ToArray();
        await services.GetRequiredService<IWorkflowTriggerBindingStore>().PrepareActivationAsync(activation, claims);
        await services.GetRequiredService<IRecurringTriggerScheduleStore>().PrepareActivationAsync(activation, []);

        var activationSwitch = services.GetRequiredService<IWorkflowActivationSwitch>();
        try
        {
            var transition = await activationSwitch.TryActivateAsync(new(definition, "Published", activation, WorkflowActivationSource.Publishing, expectedRevision, Now));
            if (!transition.Succeeded) await activationSwitch.TryDiscardAsync(activation);
            return new(transition.Succeeded, transition.Diagnostic, transition.Slot);
        }
        catch (TriggerOperationException refusal)
        {
            await activationSwitch.TryDiscardAsync(activation);
            return new(false, refusal.Message, null);
        }
    }

    private sealed record Publication(bool Succeeded, string? Diagnostic, WorkflowActivationSlot? Slot);

    private static string Identity(string route, string method) => "original:" + route + ":" + method;
    private static Dictionary<string, string> Metadata(string route, string? method)
    {
        var metadata = new Dictionary<string, string> { [HttpEndpointRouting.TemplateMetadataKey] = route };
        if (method is not null) metadata[HttpEndpointRouting.MethodMetadataKey] = method;
        return metadata;
    }
    private sealed class Fixture(string database, ServiceProvider provider) : IAsyncDisposable
    {
        internal static async Task<Fixture> CreateAsync()
        {
            var database = Path.Combine(Path.GetTempPath(), $"elsa-http-reservations-{Guid.NewGuid():N}.db");
            var services = new ServiceCollection();
            services.AddLogging();
            new EventsFeature().ConfigureServices(services);
            WorkflowPublicationDefaults.Add(services);
            new RuntimeArtifactsEntityFrameworkCoreFeature
            {
                ConnectionString = $"Data Source={database};Pooling=False",
                RecoveryContinuationSigningKey = new string('r', 32)
            }.ConfigureServices(services);
            new RuntimePublicationEntityFrameworkCoreFeature().ConfigureServices(services);
            new RuntimePreparedStandaloneEntityFrameworkCoreFeature().ConfigureServices(services);
            services.AddSingleton<IRuntimePreparedStartAttemptProof, ReservationOnlyPreparedOwner>();
            services.AddSingleton<IRuntimePreparedStandaloneRecipient, ReservationOnlyPreparedOwner>();
            // Select the owning feature's actual policy contribution; this component fixture installs no HTTP listener.
            IServiceCollection source = new ServiceCollection(); new WorkflowsRuntimeStandaloneHttpFeature().ConfigureServices(source);
            services.Add(Assert.Single(source, descriptor => descriptor.ServiceType == typeof(IIngressReservationPolicy)));
            var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            var fixture = new Fixture(database, provider);
            try
            {
                await provider.GetRequiredService<EfModuleMigrator<RuntimeDbContext>>().InitializeAsync();
                using var operation = fixture.Open();
                await FinalizeSchemaAsync(operation.ServiceProvider);
                return fixture;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        private static async Task FinalizeSchemaAsync(IServiceProvider services)
        {
            var context = services.GetRequiredService<RuntimeDbContext>();
            var gate = Assert.IsType<EfSchemaModuleGate>(services.GetRequiredService<EfSchemaFinalizationGates>()
                .FindModuleGate(context.GetType()));
            var store = new EfSchemaFinalizationStore(context);
            var member = new SchemaFinalizationMember("http-semantic-reservations", "fixture");
            string[] writers = ["StandaloneTriggers", "RuntimeTriggerBinding", RuntimeArtifactEfModule.SchemaFamily,
                "RuntimeOperationalState", "RuntimePostCommitOutbox"];

            foreach (var chain in gate.Families.Chains.Where(chain => writers.Contains(chain.Family)))
            {
                var record = Assert.IsType<SchemaFinalizationRecord>(await store.FindAsync(chain.Family));
                if (record.FinalizedVersion == chain.CurrentVersion) continue;
                var intent = await store.RecordIntentAsync(chain.Family, record.Revision, chain.CurrentVersion, chain.ReadableVersions, member);
                Assert.True(intent.Applied);
                var finalized = await store.CommitIntentAsync(chain.Family, intent.Record.Revision, chain.ReadableVersions, member);
                Assert.True(finalized.Applied);
            }

            await gate.RefreshAsync(context);
        }

        internal IServiceScope Open(PersistenceScope? partition = null)
        {
            var scope = provider.CreateScope(); scope.ServiceProvider.GetRequiredService<IPersistenceAccessContextBinder>()
                .Bind(PersistenceAccessContext.Scoped(partition ?? Scope.Persistence)); return scope;
        }
        public async ValueTask DisposeAsync()
        {
            await provider.DisposeAsync();
            File.Delete(database);
        }
    }
    // Resource management checks for the prepared owner, but these cases never admit or deliver an actor.
    private sealed class ReservationOnlyPreparedOwner : IRuntimePreparedStartAttemptProof, IRuntimePreparedStandaloneRecipient
    {
        public bool Selects(RuntimeStandaloneIngressSource source, RuntimeSubscriptionRecipient recipient) => false;

        public ValueTask<RuntimePreparedStartProof> ObserveAsync(TriggerScope scope, string actorReference, string issuance,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<RuntimePostCommitOutboxItem> DeliverAsync(RuntimeDeliverySourceContext source, string recipientId,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
