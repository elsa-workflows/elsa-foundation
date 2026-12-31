using Elsa.Decisions.Core;
using Elsa.Decisions.Persistence.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Decisions.Design;

public static class DecisionsDesignRegistration
{
    private static readonly ServiceDescriptor Administration = ServiceDescriptor.Scoped<IDecisionAdministration>(CreateAdministration);
    internal delegate IDecisionOperations OperationsFactory(IServiceProvider provider, IDecisionAccessPolicy policy);
    private static readonly ServiceDescriptor DefaultOperations = ServiceDescriptor.Singleton<OperationsFactory>(CreateDefault);

    /// <summary>The factory runs once per scope. The host owns the lifetime of the selected implementation.</summary>
    public static IServiceCollection UseDecisionOperations(this IServiceCollection services, Func<IServiceProvider, IDecisionOperations> create)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(create);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(OperationsFactory) && descriptor != DefaultOperations))
            throw new InvalidOperationException("Decision operations were already selected.");

        DecisionDesignCompositionCheck.BindIfRegistered(services);
        return services.Replace(ServiceDescriptor.Singleton<OperationsFactory>((provider, _) => create(provider)));
    }

    private static IDecisionAdministration CreateAdministration(IServiceProvider provider)
    {
        var policy = provider.GetRequiredService<IDecisionAccessPolicy>();
        var operations = provider.GetRequiredService<OperationsFactory>()(provider, policy)
            ?? throw new InvalidOperationException("The selected decision operations factory returned null.");
        return new ProtectedDecisionAdministration(operations, new DecisionEntryPolicy(policy));
    }

    private static IDecisionOperations CreateDefault(IServiceProvider provider, IDecisionAccessPolicy policy) =>
        new DecisionDesignService(
            provider.GetService<IDecisionReader>() ?? new UnavailableDecisionPersistence(),
            provider.GetService<IDecisionWriter>() ?? new UnavailableDecisionPersistence(),
            provider.GetRequiredService<IDecisionCompiler>(),
            provider.GetRequiredService<IDecisionEvaluator>(),
            policy,
            provider.GetRequiredService<DecisionDesignOptions>(),
            provider.GetService<TimeProvider>());

    public static IServiceCollection ValidateDecisionsDesign(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        DecisionDesignCompositionCheck.Validate(services, requirePolicy: true);
        return services;
    }

    internal static void ValidateAdministration(IServiceCollection services, bool required)
    {
        var registrations = services.Where(descriptor =>
            typeof(IDecisionAdministration).IsAssignableFrom(descriptor.ServiceType)).ToArray();
        if (registrations.Length > 1 || required && registrations.Length == 0
            || registrations.Any(descriptor => descriptor != Administration)
            || services.Any(descriptor => typeof(IDecisionOperations).IsAssignableFrom(descriptor.ServiceType)))
            throw new InvalidOperationException("Keep decision operations behind protected administration. Select them only with UseDecisionOperations.");
    }

    /// <summary>Adds decision authoring. Without an access policy, protected operations report unavailability.</summary>
    public static IServiceCollection AddDecisionsDesign(this IServiceCollection services, DecisionDesignOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        DecisionDesignCompositionCheck.Validate(services, requirePolicy: false);
        services.TryAddSingleton(options ?? new DecisionDesignOptions());
        services.TryAddScoped<IDecisionAccessPolicy, UnsupportedDecisionAccessPolicy>();
        services.TryAdd(DefaultOperations);
        services.TryAdd(Administration);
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
