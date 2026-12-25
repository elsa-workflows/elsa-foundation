using Elsa.Activities.Runtime.Contracts;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Exceptions;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Activities.Primitives.Activation;

/// <summary>
/// Creates and hydrates one fresh CLR activity in an owned child scope per invocation attempt. The child scope is bound
/// to the partition of the scope this activator lives in, so services injected into the activity work in the
/// partition the activation runs under rather than in the host's.
/// </summary>
public sealed class ClrActivityActivator(
    IServiceScopeFactory scopeFactory,
    IWellKnownTypeRegistry typeRegistry,
    IPayloadSerializer payloadSerializer,
    IPersistenceAccessContextAccessor persistenceAccessContextAccessor) : IActivityActivationStrategy
{
    public string ConsumerKey => WellKnownRuntimeActivityConsumers.ClrActivity;
    public IReadOnlyCollection<string> SupportedSchemaVersions => [RuntimeActivityDescriptor.InitialSchemaVersion];
    public bool RequiresInputHydration => true;

    public async ValueTask<ActivityActivationLease> ActivateAsync(
        ActivityActivationStrategyRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (!StringComparer.Ordinal.Equals(request.Contract.DescriptorKind, typeof(ClrActivityDescriptor).FullName))
            throw new InvalidOperationException($"CLR activation cannot handle descriptor kind '{request.Contract.DescriptorKind}'.");

        var descriptor = payloadSerializer.Deserialize<ClrActivityDescriptor>(request.Contract.DescriptorPayload);
        if (!typeRegistry.TryGetTypeOrDefault(descriptor.TypeAlias, out var activityType))
            throw new UnknownActivityTypeException(descriptor.TypeAlias);
        if (!typeof(Runtime.Core.Contracts.IActivity).IsAssignableFrom(activityType))
            throw new InvalidOperationException($"Registered CLR activity type '{activityType.FullName}' does not implement {nameof(Runtime.Core.Contracts.IActivity)}.");

        var scope = await scopeFactory.CreateAsyncScopeAsync(persistenceAccessContextAccessor.Current.Scope);
        Runtime.Core.Contracts.IActivity? activity = null;
        try
        {
            activity = (Runtime.Core.Contracts.IActivity)ActivatorUtilities.CreateInstance(scope.ServiceProvider, activityType);
            return new ActivityActivationLease(activity, scope);
        }
        catch (Exception activationException)
        {
            Exception? disposalException;
            if (activity is not null)
            {
                try
                {
                    await new ActivityActivationLease(activity, scope).DisposeAsync();
                    disposalException = null;
                }
                catch (Exception exception)
                {
                    disposalException = exception;
                }
            }
            else
            {
                try
                {
                    await scope.DisposeAsync();
                    disposalException = null;
                }
                catch (Exception exception)
                {
                    disposalException = exception;
                }
            }

            if (disposalException is not null)
                throw new AggregateException("Activity activation and activation cleanup both failed.", activationException, disposalException);
            throw;
        }
    }
}
