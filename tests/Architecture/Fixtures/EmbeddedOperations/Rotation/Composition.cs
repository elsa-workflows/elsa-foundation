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

    public static void AddRotation(this IServiceCollection services) =>
        services.TryAddScoped<ISecretAdministration>(provider => Create(provider, replacement: false));

    public static void UseRotation(this IServiceCollection services, RotationSelection selection)
    {
        if (selection is not (RotationSelection.Original or RotationSelection.Replacement))
            throw new ArgumentOutOfRangeException(nameof(selection));
        if (services.Any(descriptor => descriptor.ServiceType == typeof(ExplicitSelection)))
            throw new InvalidOperationException("Choose one rotation implementation.");

        services.AddSingleton(new ExplicitSelection());
        services.Replace(ServiceDescriptor.Scoped<ISecretAdministration>(
            provider => Create(provider, selection == RotationSelection.Replacement)));
    }

    private static ProtectedRotation Create(IServiceProvider provider, bool replacement)
    {
        var probe = provider.GetRequiredService<RotationProbe>();
        IRotationImplementation implementation = replacement ? new ReplacementRotation(probe) : new DefaultRotation(probe);
        return new ProtectedRotation(new RotationPolicy(probe), implementation);
    }
}

internal sealed class RotationFeature(RotationSelection selection) : IShellFeature
{
    public void ConfigureServices(IServiceCollection services)
    {
        if (selection != RotationSelection.Default)
            services.UseRotation(selection);
        services.AddRotation();
    }
}

// The test harness calls ordinary, statically bound methods on the generated consumer contract.
public sealed class RotationExample : IRotationExample
{
    public Type Contract => typeof(ISecretAdministration);
    public Type[] PrivateTypes => [typeof(IRotationImplementation), typeof(DefaultRotation), typeof(ReplacementRotation),
        typeof(ProtectedRotation), typeof(RotationPolicy)];

    public void Register(IServiceCollection services, RotationSelection selection, bool feature)
    {
        if (feature)
            new RotationFeature(selection).ConfigureServices(services);
        else if (selection == RotationSelection.Default)
            services.AddRotation();
        else
            services.UseRotation(selection);
    }

    public Task<string> RotateAsync(IServiceProvider provider, RotationInput input, CancellationToken cancellationToken) =>
        provider.GetRequiredService<ISecretAdministration>().RotateAsync(input, cancellationToken);

    public Task<bool> PreviewAsync(IServiceProvider provider, RotationInput input, CancellationToken cancellationToken) =>
        provider.GetRequiredService<ISecretAdministration>().Can.RotateAsync(input, cancellationToken);

    public Task<RotationAttempt> AttemptAsync(IServiceProvider provider, RotationInput input, CancellationToken cancellationToken) =>
        provider.GetRequiredService<ISecretAdministration>().Try.RotateAsync(input, cancellationToken);
}
