using System.Text.Json;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Primitives.Persistence;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Auditing;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OperationsFactory = Elsa.Secrets.Core.Management.SecretsCoreServiceCollectionExtensions.OperationsFactory;
using Xunit;
using Xunit.Abstractions;

namespace Elsa.Secrets.Tests;

[Trait("Category", "ProtectedOperation")]
public sealed class ProtectedSecretOperationTests(ITestOutputHelper output)
{
    private const string Project = "modules/Secrets/src/Core/Elsa.Secrets.Core.csproj";
    private const string Tenant = "test-tenant";
    private const string Name = "payments.api";
    private static readonly (string Permission, string TenantId, string? Resource) RotationCheck = ("SECRETS:UPDATE-VALUE", Tenant, Name);
    private static string? Revision => Environment.GetEnvironmentVariable("ELSA_TEST_REVISION");

    [Fact]
    public void The_inventory_includes_each_operation_of_the_compiled_contract()
    {
        var contract = typeof(ISecretAdministration);
        var operations = contract.GetInterfaces().Append(contract)
            .SelectMany(type => type.GetMethods())
            .Where(method => !method.IsSpecialName && !method.IsStatic)
            .Select(method => method.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(operations);
        Assert.Distinct(operations);
        var attempts = typeof(ISecretAdministrationAttempts).GetMethods().Select(method => method.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(operations, typeof(ISecretAdministrationPermissions).GetMethods().Select(method => method.Name).Order(StringComparer.Ordinal));
        var requested = contract.GetMethods().Where(method => method.IsDefined(typeof(GenerateTryAttribute), false))
            .Select(method => method.Name).Order(StringComparer.Ordinal);
        Assert.Equal(requested, attempts);
        foreach (var method in contract.GetMethods().Where(method => !method.IsSpecialName))
        {
            var can = typeof(ISecretAdministrationPermissions).GetMethod(method.Name)!;
            Assert.Equal(typeof(Task<bool>), can.ReturnType);
            Assert.Equal(Parameters(method), Parameters(can));
            if (typeof(ISecretAdministrationAttempts).GetMethod(method.Name) is not { } attempt)
                continue;
            Assert.Equal(Parameters(method), Parameters(attempt));
            var outcome = method.ReturnType == typeof(Task)
                ? typeof(OperationAuthorization)
                : typeof(AuthorizationAttempt<>).MakeGenericType(Assert.Single(method.ReturnType.GenericTypeArguments));
            Assert.Equal(typeof(Task<>).MakeGenericType(outcome), attempt.ReturnType);
        }

        static IEnumerable<(string?, Type, bool, object?)> Parameters(System.Reflection.MethodInfo method) =>
            method.GetParameters().Select(parameter => (parameter.Name, parameter.ParameterType, parameter.IsOptional, parameter.DefaultValue));
        output.WriteLine("Elsa.ProtectedContract " + JsonSerializer.Serialize(new
        {
            head = Revision, project = Project, contract = contract.FullName, operations, attempts
        }));
    }

    public static IEnumerable<object[]> Scenarios()
    {
        foreach (var (method, permission) in new[]
        {
            (nameof(ISecretAdministration.CreateAsync), "secrets:write"),
            (nameof(ISecretAdministration.CreatePendingAsync), "secrets:write"),
            (nameof(ISecretAdministration.FindAsync), "secrets:read"),
            (nameof(ISecretAdministration.ListAsync), "secrets:read"),
            (nameof(ISecretAdministration.RotateAsync), "secrets:update-value"),
            (nameof(ISecretAdministration.UpdateAsync), "secrets:write"),
            (nameof(ISecretAdministration.RevokeAsync), "secrets:delete"),
            (nameof(ISecretAdministration.TestAsync), "secrets:test"),
            (nameof(ISecretAdministration.DeleteAsync), "secrets:delete"),
        })
        foreach (var replacement in new[] { false, true })
        foreach (var granted in new[] { false, true })
            yield return [method, permission, replacement, granted];
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task The_selected_implementation_runs_once_only_when_permitted(
        string operation, string permission, bool replacement, bool granted)
    {
        var records = new InMemorySecretRecordStore();
        var calls = new List<string>();
        var alternative = new AlternativeOperations();
        var policy = new ObservedCaller(granted);
        var services = ServicesFor(policy).AddSingleton<ISecretRecordStore>(records);
        if (replacement)
            services.UseSecretOperations(_ => alternative);
        services.AddSecretsCore();

        // Observe entry to the actual selected implementation, leaving the public registration intact.
        var descriptor = Assert.Single(services, item => item.ServiceType == typeof(OperationsFactory));
        var selection = Assert.IsType<OperationsFactory>(descriptor.ImplementationInstance);
        services.Replace(ServiceDescriptor.Singleton<OperationsFactory>(provider =>
        {
            var selected = selection(provider);
            if (replacement)
                Assert.Same(alternative, selected);
            else
                Assert.IsType<DefaultSecretOperations>(selected);
            return new ObservedSecretOperations(selected, calls);
        }));

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        var manager = Assert.Single(scope.ServiceProvider.GetServices<ISecretAdministration>());
        Assert.Empty(scope.ServiceProvider.GetServices<ISecretOperations>());
        if (operation is not (nameof(ISecretAdministration.CreateAsync) or nameof(ISecretAdministration.CreatePendingAsync)))
        {
            var seed = ActivatorUtilities.CreateInstance<DefaultSecretOperations>(scope.ServiceProvider);
            await seed.CreateAsync(Tenant, new CreateSecretRequest { Name = Name, Value = "prior" });
        }
        var before = await records.FindWithRevisionAsync(Tenant, Name);

        if (granted)
            await InvokeAsync();
        else
            await Assert.ThrowsAsync<PermissionDeniedException>(InvokeAsync);

        var decision = Assert.Single(policy.Calls);
        Assert.Equal((PermissionKey.NormalizeRequirement(permission), Tenant), (decision.Permission, decision.TenantId));
        Assert.Equal(operation == nameof(ISecretAdministration.ListAsync) ? null : Name, decision.Resource);
        var after = await records.FindWithRevisionAsync(Tenant, Name);
        var changesState = granted && operation is not (nameof(ISecretAdministration.FindAsync) or nameof(ISecretAdministration.TestAsync) or nameof(ISecretAdministration.ListAsync));
        var persisted = before?.Revision != after?.Revision;
        Assert.Equal(changesState && !replacement, persisted);
        Assert.Equal(changesState && replacement ? 1 : 0, alternative.Writes);
        Assert.Equal(granted && replacement ? 1 : 0, alternative.Calls);
        if (granted)
            Assert.Equal(operation, Assert.Single(calls));
        else
            Assert.Empty(calls);
        if (!replacement && granted)
        {
            Assert.NotNull(after);
            var status = operation switch
            {
                nameof(ISecretAdministration.DeleteAsync) => SecretStatus.Deleted,
                nameof(ISecretAdministration.RevokeAsync) => SecretStatus.Revoked,
                _ => SecretStatus.Active
            };
            Assert.Equal(status, after.Secret.Status);
            if (operation == nameof(ISecretAdministration.UpdateAsync))
                Assert.Equal(("Updated", "Changed"), (after.Secret.DisplayName, after.Secret.Description));
            Assert.Equal(operation == nameof(ISecretAdministration.RotateAsync) ? 2 : 1, after.Secret.Versions.Count);
        }
        output.WriteLine("Elsa.ProtectedOperation " + JsonSerializer.Serialize(new
        {
            head = Revision, scope = "production", project = Project, contract = typeof(ISecretAdministration).FullName, operation,
            registration = replacement ? "replacement" : "default", outcome = granted ? "granted" : "denied",
            authorizations = policy.Calls.Count, invocations = calls.Count, mutations = (persisted ? 1 : 0) + alternative.Writes
        }));

        async Task InvokeAsync()
        {
            if (operation == nameof(ISecretAdministration.ListAsync))
            {
                var page = await manager.ListAsync(Tenant, new SecretQuery());
                Assert.Equal(Name, Assert.Single(page.Items).Name);
                Assert.Equal(1, page.TotalCount);
                return;
            }

            if (operation == nameof(ISecretAdministration.CreatePendingAsync))
            {
                var creation = await manager.CreatePendingAsync(Tenant, new CreateSecretRequest { Name = Name, Value = "pending" });
                creation.Commit();
                return;
            }

            if (operation == nameof(ISecretAdministration.DeleteAsync))
            {
                Assert.True(await manager.DeleteAsync(Tenant, Name));
                return;
            }

            if (operation == nameof(ISecretAdministration.TestAsync))
            {
                Assert.True((await manager.TestAsync(Tenant, Name)).Succeeded);
                return;
            }

            var metadata = operation switch
            {
                nameof(ISecretAdministration.CreateAsync) => await manager.CreateAsync(Tenant, new CreateSecretRequest { Name = Name, Value = "created" }),
                nameof(ISecretAdministration.FindAsync) => await manager.FindAsync(Tenant, Name),
                nameof(ISecretAdministration.UpdateAsync) => await manager.UpdateAsync(Tenant, Name, "Updated", "Changed"),
                nameof(ISecretAdministration.RevokeAsync) => await manager.RevokeAsync(Tenant, Name),
                nameof(ISecretAdministration.RotateAsync) => await manager.RotateAsync(Tenant, Name, new RotateSecretRequest { Value = "rotated", ExpectedVersion = 1 }),
                _ => throw new ArgumentOutOfRangeException(nameof(operation))
            };
            Assert.NotNull(metadata);
            Assert.Equal((Tenant, Name), (metadata.TenantId, metadata.Name));
            int? expectedVersion = operation switch
            {
                _ when replacement => 99,
                nameof(ISecretAdministration.RotateAsync) => 2,
                nameof(ISecretAdministration.RevokeAsync) => null,
                _ => 1
            };
            Assert.Equal(expectedVersion, metadata.CurrentVersion);
        }
    }

    [Fact]
    public async Task A_permitted_preview_cannot_authorize_rotation_after_permission_is_withdrawn()
    {
        var caller = new ObservedCaller(true);
        var operations = new AlternativeOperations();
        await using var container = ServicesFor(caller)
            .UseSecretOperations(_ => operations)
            .BuildServiceProvider(validateScopes: true);
        await using var scope = container.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();
        var request = new RotateSecretRequest { Value = "replacement" };

        Assert.True(await service.Can.RotateAsync(Tenant, "Payments.Api", request));
        Assert.Equal([RotationCheck], caller.Calls);
        Assert.Equal(0, operations.Calls);

        caller.Granted = false;
        var attempt = await service.Try.RotateAsync(Tenant, "Payments.Api", request);

        Assert.Equal(OperationAuthorization.Forbidden, attempt.Status);
        Assert.Equal([RotationCheck, RotationCheck], caller.Calls);
        Assert.Equal(0, operations.Calls);
    }

    [Fact]
    public async Task A_permitted_attempt_rotates_once_and_a_stale_retry_raises_the_version_conflict()
    {
        var caller = new ObservedCaller(true);
        await using var container = ServicesFor(caller).AddSecretsCore().BuildServiceProvider(validateScopes: true);
        await using var scope = container.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();
        var records = scope.ServiceProvider.GetRequiredService<ISecretRecordStore>();
        await service.CreateAsync(Tenant, new CreateSecretRequest { Name = Name, Value = "prior" });
        var request = new RotateSecretRequest { Value = "replacement", ExpectedVersion = 1 };
        caller.Calls.Clear();

        var attempt = await service.Try.RotateAsync(Tenant, Name, request);

        Assert.Equal(OperationAuthorization.Granted, attempt.Status);
        Assert.Equal(2, attempt.Value.CurrentVersion);
        Assert.Equal([RotationCheck], caller.Calls);
        var rotated = await records.FindWithRevisionAsync(Tenant, Name);
        Assert.NotNull(rotated);
        Assert.Equal(2, rotated.Secret.Versions.Count);

        var conflict = await Assert.ThrowsAsync<SecretVersionConflictException>(() => service.Try.RotateAsync(Tenant, Name, request));

        Assert.Equal(2, conflict.CurrentVersion);
        Assert.Equal([RotationCheck, RotationCheck], caller.Calls);
        Assert.Equal(rotated.Revision, (await records.FindWithRevisionAsync(Tenant, Name))?.Revision);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Web_composition_preserves_the_explicit_selection_in_either_order(bool selectFirst)
    {
        var services = new ServiceCollection();
        var caller = new ObservedCaller(true);
        var factoryCalls = 0;
        services.AddScoped<ISecretCaller>(_ => caller);
        if (!selectFirst)
            services.AddSecrets();

        services.UseSecretOperations(_ =>
        {
            factoryCalls++;
            return new AlternativeOperations();
        });
        if (selectFirst)
            services.AddSecrets();
        services.AddSecretsCore();
        Assert.Throws<InvalidOperationException>(() => services.UseSecretOperations(_ => new AlternativeOperations()));
        await using var host = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var first = host.CreateAsyncScope();
        await using var second = host.CreateAsyncScope();
        var service = Assert.Single(first.ServiceProvider.GetServices<ISecretAdministration>());
        Assert.Same(service, first.ServiceProvider.GetRequiredService<ISecretAdministration>());
        Assert.NotSame(service, second.ServiceProvider.GetRequiredService<ISecretAdministration>());
        Assert.Equal(2, factoryCalls);
        Assert.Equal(99, (await service.FindAsync(Tenant, Name))!.CurrentVersion);
        Assert.Equal(("SECRETS:READ", Tenant, Name), Assert.Single(caller.Calls));
    }

    [Fact]
    public async Task A_registered_integration_shares_the_scoped_implementation_and_checks_both_permissions_by_default()
    {
        var caller = new ObservedCaller(true);
        var calls = new List<string>();
        var selections = 0;
        var services = IntegrationServices(caller)
            .DecorateDefaultSecretOperations(operations =>
            {
                selections++;
                return new ObservedSecretOperations(operations, calls);
            });
        await using var container = services.BuildServiceProvider(validateScopes: true);
        await using var scope = container.CreateAsyncScope();
        var credentials = scope.ServiceProvider.GetRequiredService<TestIntegration>().Credentials;
        var administration = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();
        var field = new ManagedSecretField(Tenant, "Example", "instance", "token");
        const string name = "sample:example:token";
        await credentials.CreateAsync(field, "example");
        Assert.Equal(SecretBinding.External, await credentials.CheckBindingAsync(Tenant, name, previousOwnerId: null));
        Assert.NotNull(await administration.FindAsync(Tenant, name));

        Assert.Equal(1, selections);
        Assert.Equal(["CreateAsync", "FindAsync", "FindAsync"], calls);
        Assert.Equal(["SAMPLE:MANAGE", "SECRETS:WRITE", "SAMPLE:BIND", "SECRETS:READ", "SECRETS:READ"],
            caller.Calls.Select(call => call.Permission));
        Assert.All(caller.Calls, call => Assert.Equal((Tenant, name), (call.TenantId, call.Resource)));
        Assert.Null(scope.ServiceProvider.GetService<ManagedSecrets>());
        Assert.Null(scope.ServiceProvider.GetService<ISecretOperations>());
    }

    [Fact]
    public async Task A_runtime_field_never_falls_back_to_reading_the_secret_by_name()
    {
        await using var container = IntegrationServices(new ObservedCaller(true), runtimeField: "token")
            .UseSecretValueResolver<NameOnlyResolver>()
            .BuildServiceProvider(validateScopes: true);
        await using var scope = container.CreateAsyncScope();
        var credentials = scope.ServiceProvider.GetRequiredService<TestIntegration>().Credentials;
        var field = new ManagedSecretField(Tenant, "Example", "original", "token");
        await credentials.CreateAsync(field, "original-value");

        await Assert.ThrowsAsync<SecretNameInUseException>(() =>
            credentials.OpenRuntimeFieldAsync(field with { OwnerId = "replacement" }));
    }

    [Fact]
    public async Task An_exchange_never_falls_back_to_reading_the_temporary_value_by_name()
    {
        await using var container = IntegrationServices(new ObservedCaller(true))
            .UseSecretValueResolver<NameOnlyResolver>()
            .BuildServiceProvider(validateScopes: true);
        await using var scope = container.CreateAsyncScope();
        var credentials = scope.ServiceProvider.GetRequiredService<TestIntegration>().Credentials;
        var field = new ManagedSecretField(Tenant, "Example", "original", "temporary");
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        await credentials.BeginExchangeAsync(field, 1, "token", "temporary-value", clock.GetUtcNow().AddMinutes(1));

        await Assert.ThrowsAsync<SecretNotFoundException>(() => credentials.ClaimExchangeAsync(field, 1, "token"));
    }

    [Theory]
    [InlineData("create")]
    [InlineData("consume")]
    public async Task A_single_use_exchange_requires_audit_delivery_at_issue_and_consumption(string rejectedOperation)
    {
        await using var container = IntegrationServices(new ObservedCaller(true))
            .AddSingleton<ISecretAuditSink>(new RejectExchangeAudit(rejectedOperation))
            .BuildServiceProvider(validateScopes: true);
        await using var scope = container.CreateAsyncScope();
        var credentials = scope.ServiceProvider.GetRequiredService<TestIntegration>().Credentials;
        var field = new ManagedSecretField(Tenant, "Example", "original", "temporary");
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        Task BeginAsync() => credentials.BeginExchangeAsync(field, 1, "token", "temporary-value", clock.GetUtcNow().AddMinutes(1));

        if (rejectedOperation == "create")
        {
            await Assert.ThrowsAsync<TimeoutException>(BeginAsync);
            return;
        }

        await BeginAsync();
        await Assert.ThrowsAsync<TimeoutException>(() => credentials.ClaimExchangeAsync(field, 1, "token"));
        await Assert.ThrowsAsync<SecretNotFoundException>(() => credentials.ClaimExchangeAsync(field, 1, "token"));
    }

    private sealed class RejectExchangeAudit(string rejectedOperation) : ISecretAuditSink
    {
        public ValueTask RecordAsync(SecretOperationAuditRecord record, CancellationToken cancellationToken) =>
            record.Operation == rejectedOperation && record.Outcome == "succeeded"
                ? ValueTask.FromException(new TimeoutException())
                : ValueTask.CompletedTask;
    }

    private static IServiceCollection ServicesFor(ISecretCaller caller) =>
        new ServiceCollection()
            .AddScoped(_ => caller)
            .Configure<SecretsOptions>(options => options.EncryptionKey = "test-only-encryption-key");

    private static IServiceCollection IntegrationServices(ISecretCaller caller, string? runtimeField = null) =>
        ServicesFor(caller).AddManagedSecrets("sample", "sample:manage", "sample:bind", credentials => new TestIntegration(credentials), runtimeField);

    private sealed class NameOnlyResolver : ISecretValueResolver
    {
        public Task<ResolvedSecret> ResolveAsync(string tenantId, SecretReference reference, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Managed reads must check the owner before opening the payload.");
    }

    private sealed class TestIntegration(ManagedSecrets credentials)
    {
        public ManagedSecrets Credentials { get; } = credentials;
    }

    [Fact]
    public async Task The_selected_implementation_cannot_browse_when_a_required_filter_is_missing()
    {
        var alternative = new AlternativeOperations();
        var services = new ServiceCollection().AddScoped<ISecretCaller>(_ => new ObservedCaller(true))
            .AddScoped<IPermissionResourceHandler, RestrictedSecretName>()
            .UseSecretOperations(_ => alternative);
        await using var host = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = host.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();
        Assert.False(await service.Can.ListAsync(Tenant, new SecretQuery()));
        await Assert.ThrowsAsync<PermissionDeniedException>(() => service.ListAsync(Tenant, new SecretQuery()));
        Assert.Equal(0, alternative.Calls);
    }

    [Fact]
    public void Direct_implementation_and_service_registrations_are_rejected_at_composition()
    {
        var raw = new ServiceCollection().AddScoped<ISecretOperations, AlternativeOperations>();
        var service = new ServiceCollection().AddScoped<ISecretAdministration>(_ => throw new InvalidOperationException());
        Assert.Throws<InvalidOperationException>(() => raw.AddSecretsCore());
        Assert.Throws<InvalidOperationException>(() => service.AddSecretsCore());
        Assert.Throws<ArgumentException>(() => new ServiceCollection()
            .AddManagedSecrets("sample", "sample:manage", "invalid", credentials => new TestIntegration(credentials)));
    }

    private sealed class ObservedCaller(bool granted) : ISecretCaller
    {
        public string ActorId => "operator";
        public bool Granted { get; set; } = granted;
        public List<(string Permission, string TenantId, string? Resource)> Calls { get; } = [];

        public Task<OperationAuthorization> AuthorizeAsync(string permission, string tenantId, string? normalizedName, CancellationToken cancellationToken)
        {
            Calls.Add((permission, tenantId, normalizedName));
            return Task.FromResult(Granted ? OperationAuthorization.Granted : OperationAuthorization.Forbidden);
        }
    }

    private sealed class AlternativeOperations : ISecretOperations
    {
        public int Calls { get; private set; }
        public int Writes { get; private set; }

        public Task<SecretMetadata> CreateAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(Observe(tenantId, request.Name));

        public Task<PendingSecretCreation> CreatePendingAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken)
        {
            Observe(tenantId, request.Name);
            return Task.FromResult(new PendingSecretCreation(() => Task.CompletedTask));
        }

        public Task<Page<SecretMetadata>> ListAsync(string tenantId, SecretQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(Page.Of<SecretMetadata>([Observe(tenantId, Name, writes: false)], 1));

        public Task<SecretMetadata?> FindAsync(string tenantId, string name, CancellationToken cancellationToken) =>
            Task.FromResult<SecretMetadata?>(Observe(tenantId, name, writes: false));

        public Task<SecretMetadata> RotateAsync(string tenantId, string name, RotateSecretRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(Observe(tenantId, name));

        public Task<SecretMetadata> UpdateAsync(string tenantId, string name, string? displayName, string? description, CancellationToken cancellationToken) =>
            Task.FromResult(Observe(tenantId, name));

        public Task<SecretMetadata?> RevokeAsync(string tenantId, string name, CancellationToken cancellationToken) =>
            Task.FromResult<SecretMetadata?>(Observe(tenantId, name));

        public Task<SecretTestResult> TestAsync(string tenantId, string name, CancellationToken cancellationToken)
        {
            Observe(tenantId, name, writes: false);
            return Task.FromResult(SecretTestResult.Success());
        }

        public Task<bool> DeleteAsync(string tenantId, string name, string? expectedOwnerId, CancellationToken cancellationToken)
        {
            Observe(tenantId, name);
            return Task.FromResult(true);
        }

        private SecretMetadata Observe(string tenantId, string name, bool writes = true)
        {
            Calls++;
            if (writes)
                Writes++;
            return new SecretMetadata { Name = name, TenantId = tenantId, CurrentVersion = 99 };
        }
    }
}
