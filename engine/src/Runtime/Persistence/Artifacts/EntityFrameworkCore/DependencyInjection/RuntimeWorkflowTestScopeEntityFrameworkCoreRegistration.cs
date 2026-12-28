using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Tasks.Core;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Runtime.Services.Recovery;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;

internal static class RuntimeWorkflowTestScopeEntityFrameworkCoreRegistration
{
    public static IServiceCollection AddRuntimeWorkflowTestScopeEntityFrameworkCore(this IServiceCollection services, RuntimeWorkflowTestScopeEntityFrameworkCoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        var snapshot = services.ToArray();
        try
        {
            var provider = EfRelationalProviderBinding.Normalize(options.Provider);
            _ = EfRelationalProviderBinding.ExpectedProviderName(options.Provider);
            var existing = WorkflowTestScopeStoreBackend.Find(services);
            if (existing?.Name == WorkflowTestScopeStoreBackend.EntityFramework)
            {
                existing.EnsureOwnsRegisteredContracts(services);
                var prior = services
                    .Select(descriptor => descriptor.ImplementationInstance)
                    .OfType<RuntimeWorkflowTestScopeEntityFrameworkCoreOptions>()
                    .SingleOrDefault();
                if (prior is null || !OptionsEqual(prior, options))
                    throw new InvalidOperationException("Runtime test-scope EF persistence is already registered with different provider options.");
                return services;
            }


            if (existing is not null) existing.EnsureOwnsRegisteredContracts(services);
            else EnsureNoScopeRegistrations(services);
            RuntimeEfContextRegistration.EnsureRecoveryContinuationSigningKeyCompatible(services, options.RecoveryContinuationSigningKey, "Runtime test scopes");
            RuntimeEfContextRegistration.EnsureCompatible(services, provider, options.ConnectionString, options.ConnectionName, options.Schema, options.Pooling);
            RuntimeEfContextRegistration.EnsureContextIsAvailable(
                services,
                provider,
                "Runtime test scopes",
                RuntimeArtifactStoreBackend.Find(services) is { } artifactBackend ? artifactBackend.Owns : null);
            var remove = existing?.PrepareRemoveOwnedArtifacts(services);
            if (existing is not null && existing.Name != WorkflowTestScopeStoreBackend.EntityFramework)
                services.RemoveAll<WorkflowTestScopeProviderRegistration>();
            services.ClaimWorkflowTestScopeProvider(typeof(EfWorkflowTestScopeStore));
            services.AddSingleton(new RuntimeWorkflowTestScopeEntityFrameworkCoreOptions
            {
                Provider = options.Provider,
                ConnectionString = options.ConnectionString,
                ConnectionName = options.ConnectionName,
                Schema = options.Schema,
                Pooling = options.Pooling,
                RecoveryContinuationSigningKey = options.RecoveryContinuationSigningKey
            });
            services.AddOptions<RuntimeRecoveryContinuationOptions>().Configure(configuredOptions =>
            {
                if (!string.IsNullOrWhiteSpace(options.RecoveryContinuationSigningKey))
                    configuredOptions.SigningKey = options.RecoveryContinuationSigningKey;
                configuredOptions.AllowEphemeralDevelopmentKey = false;
            });
            services.TryAddSingleton<IRuntimeRecoveryContinuationCodec, HmacRuntimeRecoveryContinuationCodec>();
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IStartupTask, ValidateRuntimeRecoveryContinuationCodecStartupTask>());

            var owned = new List<ServiceDescriptor> { services.Last() };
            var artifact = RuntimeArtifactStoreBackend.Find(services);
            if (artifact?.Name == RuntimeArtifactStoreBackend.EntityFramework)
                owned.AddRange(RuntimeEfContextRegistration.ContextRegistrations(services, provider).Where(artifact.Owns));
            else
                owned.AddRange(RuntimeEfContextRegistration.AddContext(services, provider, options.ConnectionString, options.ConnectionName, options.Schema, options.Pooling));

            services.AddScoped<EfWorkflowTestScopeStore>();
            var concrete = services.Last();
            owned.Add(concrete);
            services.RemoveAll<IWorkflowTestScopeStore>();
            services.RemoveAll<IWorkflowTestScopeAdmissionStore>();
            var store = ServiceDescriptor.Scoped<IWorkflowTestScopeStore>(serviceProvider =>
                serviceProvider.GetRequiredService<EfWorkflowTestScopeStore>());
            var admission = ServiceDescriptor.Scoped<IWorkflowTestScopeAdmissionStore>(serviceProvider =>
                serviceProvider.GetRequiredService<EfWorkflowTestScopeStore>());
            services.Add(store);
            services.Add(admission);
            owned.AddRange([store, admission]);
            WorkflowTestScopeStoreBackend.Register(
                services,
                new(WorkflowTestScopeStoreBackend.EntityFramework, owned));
            remove?.Invoke(services);
            return services;
        }
        catch { services.Clear(); foreach (var descriptor in snapshot) services.Add(descriptor); throw; }
    }
    private static bool OptionsEqual(RuntimeWorkflowTestScopeEntityFrameworkCoreOptions a, RuntimeWorkflowTestScopeEntityFrameworkCoreOptions b) => StringComparer.Ordinal.Equals(EfRelationalProviderBinding.Normalize(a.Provider), EfRelationalProviderBinding.Normalize(b.Provider)) && a.ConnectionString == b.ConnectionString && a.ConnectionName == b.ConnectionName && a.RecoveryContinuationSigningKey == b.RecoveryContinuationSigningKey;
    private static void EnsureNoScopeRegistrations(IServiceCollection services)
    {
        if (services.Any(x => x.ServiceType == typeof(IWorkflowTestScopeStore) || x.ServiceType == typeof(IWorkflowTestScopeAdmissionStore)))
            throw new InvalidOperationException("Runtime test-scope EF persistence refuses to replace an unowned test-scope registration.");
    }
}
