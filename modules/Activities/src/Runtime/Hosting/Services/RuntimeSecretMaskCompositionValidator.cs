using CShells.Lifecycle;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Activities.Runtime.Services;

/// <summary>The service collection the runtime was composed in, read again at shell activation.</summary>
internal sealed record RuntimeSecretMaskComposition(IServiceCollection Services);

/// <summary>
/// Fails shell activation when the host composes more than one <see cref="IRuntimeSecretMask"/>, naming every
/// registration, whatever order they were registered in. A host composes its mask itself; on the engine host, the
/// in-process hosting feature registers the default with <c>TryAdd</c> and runs the same count when it composes the shell.
/// </summary>
/// <remarks>
/// A replacement-contract conflict must be prevented at registration time or
/// detected at startup. Whatever registers revealed values with the mask and whatever masks with it each resolve the one
/// registration; a second registration would make one of them win by registration order. This check
/// reads the composed service collection once every feature has registered, and counts registrations rather than
/// resolving them, as <see cref="RuntimeSecretResolverCompositionValidator"/> does for the secret resolver.
/// </remarks>
internal sealed class RuntimeSecretMaskCompositionValidator(RuntimeSecretMaskComposition composition) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var registrations = ReplacementContractRegistrations.Describe<IRuntimeSecretMask>(composition.Services);
        if (registrations.Count > 1)
            throw new MultipleRuntimeSecretMasksException(registrations);

        return Task.CompletedTask;
    }

    /// <summary>Registers the check once per service collection, in the Prepare phase, before any startup work.</summary>
    internal static void Register(IServiceCollection services)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(RuntimeSecretMaskComposition)))
            return;

        services.AddSingleton(new RuntimeSecretMaskComposition(services));
        services.AddShellInitializer<RuntimeSecretMaskCompositionValidator>(LifecyclePhase.Prepare, 0);
    }
}
