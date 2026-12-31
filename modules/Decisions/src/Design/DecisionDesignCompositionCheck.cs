using CShells.Lifecycle;
using Elsa.Decisions.Persistence.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Decisions.Design;

internal sealed record DecisionDesignComposition(IServiceCollection Services);

/// <summary>Validates the completed shell registrations before any startup work resolves replacements.</summary>
internal sealed class DecisionDesignCompositionCheck(DecisionDesignComposition composition) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        Validate(composition.Services, requirePolicy: true);
        return Task.CompletedTask;
    }

    internal static void Validate(IServiceCollection services, bool requirePolicy)
    {
        DecisionsDesignRegistration.ValidateAdministration(services, requirePolicy);
        foreach (var contract in new[] { typeof(IDecisionAccessPolicy), typeof(IDecisionReader), typeof(IDecisionWriter) })
        {
            var count = services.Count(item => item.ServiceType == contract && !item.IsKeyedService);
            if (count > 1 || requirePolicy && contract == typeof(IDecisionAccessPolicy) && count != 1)
                throw new InvalidOperationException($"Decisions Design requires exactly one access policy and at most one persistence reader/writer; {contract.Name} has {count} registrations.");
        }
    }

    internal static void Register(IServiceCollection services)
    {
        if (BindIfRegistered(services))
            return;

        services.AddSingleton(new DecisionDesignComposition(services));
        services.AddShellInitializer<DecisionDesignCompositionCheck>(LifecyclePhase.Prepare, 0);
    }

    // Shells can copy both descriptors, then select a policy without enabling the feature again.
    internal static bool BindIfRegistered(IServiceCollection services)
    {
        var descriptor = services.FirstOrDefault(item => item.ServiceType == typeof(DecisionDesignComposition));
        if (descriptor?.ImplementationInstance is not DecisionDesignComposition composition)
            return false;

        if (!ReferenceEquals(composition.Services, services))
            services.Replace(ServiceDescriptor.Singleton(new DecisionDesignComposition(services)));
        return true;
    }
}
