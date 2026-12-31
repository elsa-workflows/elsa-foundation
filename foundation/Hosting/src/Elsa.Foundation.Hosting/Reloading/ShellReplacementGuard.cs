using CShells.Lifecycle;
using Elsa.Modularity.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Foundation.Hosting.Reloading;

/// <summary>Checks whether a new generation of a shell may be made, before CShells configures any of its features.</summary>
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
        EnsureSettingsAreLoaded(context.ShellId.Name);

        return inner?.PrepareAsync(context, cancellationToken) ??
            Task.FromResult(ShellSettingsPreparationResult.Unchanged(context));
    }

    /// <summary>
    /// The shell was just composed from the configuration in memory. Without this, one that is composed after the watcher met a
    /// half-written file would miss all settings of that file.
    /// </summary>
    private void EnsureSettingsAreLoaded(string shell)
    {
        var files = host.GetRequiredService<SettingsFiles>();
        var settings = files.Read();
        host.GetRequiredService<ShellReload>().Composing(shell, settings);
        if (!settings.IsMissing)
            return;
        files.Load();
        // In the words of CShells for a configuration that changes under it, so that the reload is tried again.
        throw new InvalidOperationException($"Configuration changed on disk before composing shell '{shell}'. Retry activation or reload.");
    }
}
