using Elsa.Activities;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Decisions.Workflows;

public static class DecisionsWorkflowsRegistration
{
    private static readonly ServiceDescriptor Pins = ServiceDescriptor.Scoped<IExecutableCompilationSource, DecisionPinSource>();
    private static readonly ServiceDescriptor MissingPublisher = ServiceDescriptor.Scoped<IDecisionPublicationAuthorizer, MissingPublicationAuthorizer>();
    private static readonly ServiceDescriptor HttpPublisher = ServiceDescriptor.Scoped<IDecisionPublicationAuthorizer, HttpDecisionPublicationAuthorizer>();

    /// <summary>Adds decision activities, compilation and disclosure without an HTTP host. Publication requires a trusted authorizer.</summary>
    public static IServiceCollection AddDecisionsWorkflows(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (PublicationAuthorizer(services) is null)
            services.Add(MissingPublisher);

        // AddActivity contributes a factory each time. Install it once alongside the decision pin source.
        if (!services.Contains(Pins))
        {
            services.AddActivity<EvaluateDecision>(options =>
            {
                options.BeforeExecution = DecisionPreExecution.Registration;
                options.UsesInvocationIdentity = true;
            });
            services.Add(Pins);
        }

        services.TryAddScoped<DecisionRunner>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IActivityInputSourceConstraintProvider, DecisionInputSourceConstraintProvider>());
        services.TryAddScoped<DecisionWorkflowResources>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IPermissionResourceHandler, DecisionWorkflowResourceHandler>());
        return services;
    }

    /// <summary>Selects the host's scoped publication authorizer before or after feature registration.</summary>
    public static IServiceCollection UseDecisionPublicationAuthorizer<TAuthorizer>(this IServiceCollection services)
        where TAuthorizer : class, IDecisionPublicationAuthorizer
    {
        ArgumentNullException.ThrowIfNull(services);
        var current = PublicationAuthorizer(services);
        if (current is not null && current != MissingPublisher && current != HttpPublisher)
            throw new InvalidOperationException("The host already selected a decision publication authorizer.");

        return services.Replace(ServiceDescriptor.Scoped<IDecisionPublicationAuthorizer, TAuthorizer>());
    }

    internal static void AddHttpPublisher(IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        if (services.Remove(MissingPublisher))
            services.Add(HttpPublisher);
    }

    private static ServiceDescriptor? PublicationAuthorizer(IServiceCollection services) =>
        services.SingleOrDefault(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == typeof(IDecisionPublicationAuthorizer));
}
