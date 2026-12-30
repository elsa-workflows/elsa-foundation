using CShells.Lifecycle;
using Elsa.Modularity.Core.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Foundation.Hosting;

/// <summary>Checks whether a shell may be replaced, before CShells configures any feature of its replacement.</summary>
internal sealed class ShellReplacementGuard(IServiceProvider host,
    ILogger<ShellReplacementGuard> logger, IShellSettingsPreparer? inner) : IShellSettingsPreparer
{
    internal static void Register(IServiceCollection services)
    {
        var existing = services.SingleOrDefault(descriptor =>
            descriptor.ServiceType == typeof(IShellSettingsPreparer) && !descriptor.IsKeyedService);
        var key = new object();
        if (existing is not null)
        {
            services.Remove(existing);
            // Keep the application's preparer at its original lifetime while CShells sees one unkeyed registration.
            var keyed = existing.ImplementationInstance is { } instance
                ? ServiceDescriptor.KeyedSingleton(typeof(IShellSettingsPreparer), key, instance)
                : existing.ImplementationFactory is { } factory
                    ? ServiceDescriptor.DescribeKeyed(typeof(IShellSettingsPreparer), key, (provider, _) => factory(provider), existing.Lifetime)
                    : ServiceDescriptor.DescribeKeyed(typeof(IShellSettingsPreparer), key, existing.ImplementationType!, existing.Lifetime);
            services.Add(keyed);
        }
        services.Add(ServiceDescriptor.Describe(typeof(IShellSettingsPreparer), provider => new ShellReplacementGuard(
            provider, provider.GetRequiredService<ILogger<ShellReplacementGuard>>(),
            existing is null ? null : provider.GetRequiredKeyedService<IShellSettingsPreparer>(key)),
            existing?.Lifetime ?? ServiceLifetime.Singleton));
    }

    public Task<ShellSettingsPreparationResult> PrepareAsync(ShellSettingsPreparationContext context,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var registry = host.GetRequiredService<IShellRegistry>();
        var active = registry.GetActive(context.ShellId.Name);
        if (active?.ServiceProvider.GetService<ShellRestartRequirement>() is { } requirement)
        {
            logger.LogWarning("{Feature} requires a host restart to replace the active shell {ShellName}.",
                requirement.FeatureName, context.ShellId.Name);
            throw new InvalidOperationException("The active shell requires a host restart before replacement.");
        }
        if (active is not null)
            EnsureSettingsFilesReadable();

        return inner?.PrepareAsync(context, cancellationToken) ??
            Task.FromResult(ShellSettingsPreparationResult.Unchanged(context));
    }

    /// <summary>Refuses a file that can't be read now. Its provider has emptied itself, so the new shell would miss all of its settings.</summary>
    private void EnsureSettingsFilesReadable()
    {
        if (host.GetRequiredService<IConfiguration>() is not IConfigurationRoot configuration)
            return;
        foreach (var file in configuration.Providers.OfType<FileConfigurationProvider>())
        {
            using var current = (FileConfigurationProvider)file.Source.Build(new ConfigurationBuilder());
            current.Load();
        }
    }
}
