using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Contracts = Elsa.Activities;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>Supplies the engine services selected for one activity invocation through its constructor.</summary>
internal sealed class RegisteredActivationServices(IServiceProvider services, WorkflowStateActivation? state, VariableActivation? variables,
    Native.NativeHostedCall call)
    : IKeyedServiceProvider, IServiceProviderIsKeyedService, Contracts.IActivityExecutionSettings, IExecutionWarningSink, IDisposable
{
    private readonly InvocationIdentity? _identity = call.UsesInvocationIdentity
        ? new(ReadIdentity(services, call), services.GetService<IPersistenceAccessContextAccessor>()) : null;
    private int _disposed;

    bool Contracts.IActivityExecutionSettings.UndefinedAsNull => Volatile.Read(ref _disposed) == 0
        ? call.UndefinedAsNull : throw new InvalidOperationException("The activity invocation has ended.");

    // Recorded on the step. A member path can carry a key of a protected value, so such a step keeps the protected form.
    void IExecutionWarningSink.Report(ExecutionWarning warning)
    {
        if (Volatile.Read(ref _disposed) != 0) throw new InvalidOperationException("The activity invocation has ended.");
        var kept = call.ProtectedInputs.Count > 0 || call.Secrets.Count > 0 ? warning.ProtectedForm ?? warning : warning;
        call.Warn?.Invoke(new Native.NativeWarning(kept.Code, kept.Message, kept.Severity == ExecutionWarningSeverity.Information, kept.Details));
    }

    object? IServiceProvider.GetService(Type serviceType)
    {
        if (Owns(serviceType)) return InvocationService(serviceType);
        return services.GetService(serviceType) switch
        {
            IServiceProviderIsKeyedService when serviceType == typeof(IServiceProviderIsKeyedService) => this,
            IServiceProviderIsService when serviceType == typeof(IServiceProviderIsService) => this,
            var service => service
        };
    }

    object? IKeyedServiceProvider.GetKeyedService(Type serviceType, object? serviceKey) => Owns(serviceType)
        ? serviceKey is null ? InvocationService(serviceType) : null
        : services.GetKeyedService(serviceType, serviceKey);

    object IKeyedServiceProvider.GetRequiredKeyedService(Type serviceType, object? serviceKey) => Owns(serviceType)
        ? ((IKeyedServiceProvider)this).GetKeyedService(serviceType, serviceKey) ??
          throw new InvalidOperationException("The selected registration does not expose this invocation service under the requested key.")
        : services.GetRequiredKeyedService(serviceType, serviceKey);

    bool IServiceProviderIsService.IsService(Type serviceType) => Owns(serviceType)
        ? InvocationService(serviceType) is not null
        : services.GetRequiredService<IServiceProviderIsService>().IsService(serviceType);

    bool IServiceProviderIsKeyedService.IsKeyedService(Type serviceType, object? serviceKey) => Owns(serviceType)
        ? serviceKey is null && InvocationService(serviceType) is not null
        : services.GetRequiredService<IServiceProviderIsKeyedService>().IsKeyedService(serviceType, serviceKey);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        state?.Dispose();
        variables?.Dispose();
        _identity?.Dispose();
    }

    private static bool Owns(Type serviceType) => serviceType == typeof(Contracts.IActivityWorkflowState) ||
        serviceType == typeof(Contracts.IActivityVariables) || serviceType == typeof(Contracts.IActivityExecutionSettings) ||
        serviceType == typeof(Contracts.IActivityInvocationIdentity) || serviceType == typeof(IExecutionWarningSink);

    private object? InvocationService(Type serviceType)
    {
        if (Volatile.Read(ref _disposed) != 0) return null;
        if (serviceType == typeof(Contracts.IActivityWorkflowState)) return state;
        if (serviceType == typeof(Contracts.IActivityVariables)) return variables;
        if (serviceType == typeof(Contracts.IActivityExecutionSettings) || serviceType == typeof(IExecutionWarningSink)) return this;
        return _identity;
    }

    private static Contracts.ActivityInvocationIdentity? ReadIdentity(IServiceProvider services, Native.NativeHostedCall call)
    {
        if (call.ExactStart is not { } start ||
            services.GetService<IPersistenceAccessContextAccessor>()?.Current is not
                { AccessPolicy: PersistenceAccessPolicy.Ordinary, AcrossScopes: false, Scope.Value: var tenant } ||
            tenant != start.Tenant || string.IsNullOrWhiteSpace(start.SubjectId) ||
            NativeExecutableMapper.ReadMaterialSelection(start.ExecutableSelection, start.Artifact) is not { } executable)
            return null;
        return new(executable.ArtifactId, executable.ArtifactHash, call.Node, tenant, start.SubjectId);
    }

    private sealed class InvocationIdentity(Contracts.ActivityInvocationIdentity? identity,
        IPersistenceAccessContextAccessor? access) : Contracts.IActivityInvocationIdentity, IDisposable
    {
        private Contracts.ActivityInvocationIdentity? _identity = identity;
        public Contracts.ActivityInvocationIdentity? Current =>
            Volatile.Read(ref _identity) is { } current &&
            access?.Current is { AccessPolicy: PersistenceAccessPolicy.Ordinary, AcrossScopes: false, Scope.Value: var tenant } &&
            tenant == current.TenantId ? current : null;
        public void Dispose() => Interlocked.Exchange(ref _identity, null);
    }
}
