using System.Text.Json.Nodes;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Contracts = Elsa.Activities;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>Supplies the engine services selected for one activity invocation through its constructor.</summary>
internal sealed class RegisteredActivationServices(IServiceProvider services, WorkflowStateActivation? state, Native.NativeHostedCall call)
    : IKeyedServiceProvider, IServiceProviderIsKeyedService, IDisposable
{
    private readonly InvocationScripts? _scripts = call.UsesScripts ? new(call) : null;
    private readonly InvocationIdentity? _identity = call.UsesInvocationIdentity
        ? new(ReadIdentity(services, call), services.GetService<IPersistenceAccessContextAccessor>()) : null;
    private WorkflowStateActivation? _state = state;

    object? IServiceProvider.GetService(Type serviceType)
    {
        if (serviceType == typeof(Contracts.IActivityWorkflowState)) return Volatile.Read(ref _state);
        if (serviceType == typeof(Native.INativeScripts) && _scripts is not null) return _scripts;
        if (serviceType == typeof(Contracts.IActivityInvocationIdentity)) return _identity;
        return services.GetService(serviceType) switch
        {
            IServiceProviderIsKeyedService when serviceType == typeof(IServiceProviderIsKeyedService) => this,
            IServiceProviderIsService when serviceType == typeof(IServiceProviderIsService) => this,
            var service => service
        };
    }

    object? IKeyedServiceProvider.GetKeyedService(Type serviceType, object? serviceKey) =>
        serviceType == typeof(Contracts.IActivityInvocationIdentity)
            ? serviceKey is null ? _identity : null
            : services.GetKeyedService(serviceType, serviceKey);

    object IKeyedServiceProvider.GetRequiredKeyedService(Type serviceType, object? serviceKey) =>
        serviceType == typeof(Contracts.IActivityInvocationIdentity)
            ? ((IKeyedServiceProvider)this).GetKeyedService(serviceType, serviceKey) ??
              throw new InvalidOperationException("The selected registration does not expose an invocation identity under this key.")
            : services.GetRequiredKeyedService(serviceType, serviceKey);

    bool IServiceProviderIsService.IsService(Type serviceType)
    {
        if (serviceType == typeof(Contracts.IActivityWorkflowState)) return Volatile.Read(ref _state) is not null;
        if (serviceType == typeof(Contracts.IActivityInvocationIdentity)) return _identity is not null;
        return serviceType == typeof(Native.INativeScripts) && _scripts is not null ||
            services.GetRequiredService<IServiceProviderIsService>().IsService(serviceType);
    }

    bool IServiceProviderIsKeyedService.IsKeyedService(Type serviceType, object? serviceKey) =>
        serviceType == typeof(Contracts.IActivityInvocationIdentity)
            ? serviceKey is null && _identity is not null
            : services.GetRequiredService<IServiceProviderIsKeyedService>().IsKeyedService(serviceType, serviceKey);

    public void Dispose()
    {
        Interlocked.Exchange(ref _state, null)?.Dispose();
        _scripts?.Dispose();
        _identity?.Dispose();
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

    private sealed class InvocationScripts(Native.NativeHostedCall call) : Native.INativeScripts, IDisposable
    {
        private Native.NativeHostedCall? _call = call;

        public ValueTask<Native.NativeScriptResult> EvaluateAsync(string script, JsonObject arguments, bool undefinedAsNull,
            CancellationToken cancellationToken)
        {
            var active = Volatile.Read(ref _call) ?? throw new InvalidOperationException("The script invocation has ended.");
            var evaluator = active.ScriptEvaluator ?? throw new Native.NativeScriptCompletionException("javascript.unavailable",
                $"The host composes no script engine for '{active.Activity}'.");
            return evaluator.EvaluateAsync(script, arguments, active.UndefinedAsNull, active.ScriptState, cancellationToken);
        }

        public void Dispose() => Interlocked.Exchange(ref _call, null);
    }
}
