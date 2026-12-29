using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CShells.Features;
using Elsa.Architecture.Tests;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Rotation;

internal static class RotationRegistration
{
    private sealed class ExplicitSelection;

    public static void AddRotation(this IServiceCollection services, RotationProbe probe) =>
        services.TryAddScoped<ISecretAdministration>(_ => Create(probe, replacement: false));

    public static void UseRotation(this IServiceCollection services, RotationProbe probe, RotationSelection selection)
    {
        if (selection is not (RotationSelection.Original or RotationSelection.Replacement))
            throw new ArgumentOutOfRangeException(nameof(selection));
        if (services.Any(descriptor => descriptor.ServiceType == typeof(ExplicitSelection)))
            throw new InvalidOperationException("Choose one rotation implementation.");

        services.AddSingleton(new ExplicitSelection());
        services.Replace(ServiceDescriptor.Scoped<ISecretAdministration>(
            _ => Create(probe, selection == RotationSelection.Replacement)));
    }

    private static ProtectedRotation Create(RotationProbe probe, bool replacement)
    {
        IRotationImplementation implementation = replacement ? new ReplacementRotation(probe) : new DefaultRotation(probe);
        return new ProtectedRotation(new RotationPolicy(probe), implementation);
    }
}

internal sealed class RotationFeature(RotationProbe probe, RotationSelection selection) : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        if (selection != RotationSelection.Default)
            services.UseRotation(probe, selection);
        services.AddRotation(probe);
    }
}

// The test harness calls ordinary, statically bound methods on the generated consumer contract.
public sealed class RotationExample : IRotationExample
{
    public Type Contract => typeof(ISecretAdministration);
    public Type[] PrivateTypes => [typeof(IRotationImplementation), typeof(DefaultRotation), typeof(ReplacementRotation),
        typeof(ProtectedRotation), typeof(RotationPolicy)];

    public void Register(IServiceCollection services, RotationProbe probe, RotationSelection selection, bool feature)
    {
        if (feature)
            new RotationFeature(probe, selection).ConfigureServices(services);
        else if (selection == RotationSelection.Default)
            services.AddRotation(probe);
        else
            services.UseRotation(probe, selection);
    }

    public Task<string> RotateAsync(IServiceProvider provider, RotationInput input, CancellationToken cancellationToken) =>
        provider.GetRequiredService<ISecretAdministration>().RotateAsync(input, cancellationToken);

    public Task<bool> PreviewAsync(IServiceProvider provider, RotationInput input, CancellationToken cancellationToken) =>
        provider.GetRequiredService<ISecretAdministration>().Can.RotateAsync(input, cancellationToken);

    public Task<RotationAttempt> AttemptAsync(IServiceProvider provider, RotationInput input, CancellationToken cancellationToken) =>
        provider.GetRequiredService<ISecretAdministration>().Try.RotateAsync(input, cancellationToken);
}
