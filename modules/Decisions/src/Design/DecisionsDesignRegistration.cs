using Elsa.Decisions.Core;
using Elsa.Decisions.Persistence.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Decisions.Design;

public static class DecisionsDesignRegistration
{
    /// <summary>Adds decision authoring. Without an access policy, protected operations report unavailability.</summary>
    public static IServiceCollection AddDecisionsDesign(this IServiceCollection services, DecisionDesignOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        DecisionDesignCompositionCheck.Validate(services, requirePolicy: false);
        services.TryAddSingleton(options ?? new DecisionDesignOptions());
        services.TryAddScoped<IDecisionAccessPolicy, UnsupportedDecisionAccessPolicy>();
        services.TryAddScoped(provider => new DecisionDesignService(
            provider.GetService<IDecisionReader>() ?? new UnavailableDecisionPersistence(),
            provider.GetService<IDecisionWriter>() ?? new UnavailableDecisionPersistence(),
            provider.GetRequiredService<IDecisionCompiler>(),
            provider.GetRequiredService<IDecisionEvaluator>(),
            provider.GetRequiredService<IDecisionAccessPolicy>(),
            provider.GetRequiredService<DecisionDesignOptions>()));
        DecisionDesignCompositionCheck.Register(services);
        return services;
    }

    /// <summary>Adds authoring with an adapter default. An explicit host policy takes precedence in either order.</summary>
    public static IServiceCollection AddDecisionsDesign<TDefaultPolicy>(this IServiceCollection services)
        where TDefaultPolicy : class, IDecisionAccessPolicy
    {
        services.AddDecisionsDesign();
        var current = services.Single(IsAccessPolicy);
        if (current.ImplementationType == typeof(UnsupportedDecisionAccessPolicy))
            services.Replace(new AdapterPolicy(typeof(TDefaultPolicy)));
        else if (current is AdapterPolicy && current.ImplementationType != typeof(TDefaultPolicy))
            throw new InvalidOperationException("Decisions has competing default access policies.");

        return services;
    }

    /// <summary>Selects the host's scoped policy once, before or after feature registration.</summary>
    public static IServiceCollection UseDecisionsAccessPolicy<TPolicy>(this IServiceCollection services)
        where TPolicy : class, IDecisionAccessPolicy
    {
        ArgumentNullException.ThrowIfNull(services);
        var policies = services.Where(IsAccessPolicy).ToArray();
        if (policies.Length > 1)
            throw new InvalidOperationException("Decisions has competing access policies.");
        if (policies is [var current] && current is not AdapterPolicy && current.ImplementationType != typeof(UnsupportedDecisionAccessPolicy))
            throw new InvalidOperationException("The host already selected a Decisions access policy.");

        DecisionDesignCompositionCheck.BindIfRegistered(services);
        return services.Replace(ServiceDescriptor.Scoped<IDecisionAccessPolicy, TPolicy>());
    }

    private static bool IsAccessPolicy(ServiceDescriptor descriptor) =>
        !descriptor.IsKeyedService && descriptor.ServiceType == typeof(IDecisionAccessPolicy);

    // Keep the distinction between an adapter default and a host selection when a shell copies descriptors.
    private sealed class AdapterPolicy(Type implementation)
        : ServiceDescriptor(typeof(IDecisionAccessPolicy), implementation, ServiceLifetime.Scoped);
}

internal sealed class UnsupportedDecisionAccessPolicy : IDecisionAccessPolicy
{
    public ValueTask<bool> IsAllowedAsync(DecisionCaller caller, string permission, object? resource = null, CancellationToken cancellationToken = default) =>
        ValueTask.FromException<bool>(new DecisionDesignException("unavailable", "This host has no supported decision authorization policy."));
}
