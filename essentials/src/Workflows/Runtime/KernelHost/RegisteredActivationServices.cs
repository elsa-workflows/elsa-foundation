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
    private readonly InvocationDecisions? _decisions =
        call.UsesDecisions && call.ExactStart is { } start && services.GetService<Native.INativeDecisions>() is { } evaluator
            ? new(services, evaluator, start, call.Node)
            : null;
    private WorkflowStateActivation? _state = state;

    object? IServiceProvider.GetService(Type serviceType)
    {
        if (serviceType == typeof(Contracts.IActivityWorkflowState)) return Volatile.Read(ref _state);
        if (serviceType == typeof(Native.INativeScripts) && _scripts is not null) return _scripts;
        if (serviceType == typeof(Native.IInvocationDecisionEvaluator)) return _decisions;
        return services.GetService(serviceType) switch
        {
            IServiceProviderIsKeyedService when serviceType == typeof(IServiceProviderIsKeyedService) => this,
            IServiceProviderIsService when serviceType == typeof(IServiceProviderIsService) => this,
            var service => service
        };
    }

    object? IKeyedServiceProvider.GetKeyedService(Type serviceType, object? serviceKey) =>
        services.GetKeyedService(serviceType, serviceKey);

    object IKeyedServiceProvider.GetRequiredKeyedService(Type serviceType, object? serviceKey) =>
        services.GetRequiredKeyedService(serviceType, serviceKey);

    bool IServiceProviderIsService.IsService(Type serviceType)
    {
        if (serviceType == typeof(Contracts.IActivityWorkflowState)) return Volatile.Read(ref _state) is not null;
        if (serviceType == typeof(Native.IInvocationDecisionEvaluator)) return _decisions is not null;
        return serviceType == typeof(Native.INativeScripts) && _scripts is not null ||
            services.GetRequiredService<IServiceProviderIsService>().IsService(serviceType);
    }

    bool IServiceProviderIsKeyedService.IsKeyedService(Type serviceType, object? serviceKey) =>
        services.GetRequiredService<IServiceProviderIsKeyedService>().IsKeyedService(serviceType, serviceKey);

    public void Dispose()
    {
        Interlocked.Exchange(ref _state, null)?.Dispose();
        _scripts?.Dispose();
        _decisions?.Dispose();
    }

    private sealed class InvocationDecisions(IServiceProvider services, Native.INativeDecisions evaluator,
        Native.ExactWorkflowStart start, string node) : Native.IInvocationDecisionEvaluator, IDisposable
    {
        private Native.ExactWorkflowStart? _start = start;

        public ValueTask<Native.NativeDecisionResult> EvaluateAsync(string selection, JsonObject? inputs, int operationBudget,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var active = Volatile.Read(ref _start) ?? throw new InvalidOperationException("The decision invocation has ended.");
            // A substituted backend still cannot act outside the admission's ordinary partition.
            if (services.GetService<IPersistenceAccessContextAccessor>()?.Current is not
                { AccessPolicy: PersistenceAccessPolicy.Ordinary, Scope.Value: var tenant } || tenant != active.Tenant)
                return ValueTask.FromResult(new Native.NativeDecisionResult("Refused", null,
                    new("decisions.invalid-pin", "The decision invocation belongs to another tenant.")));

            return evaluator.EvaluateAsync(new(active.Artifact, active.ExecutableSelection, node, active.Tenant,
                active.SubjectId, selection, inputs ?? [], operationBudget), cancellationToken);
        }

        public void Dispose() => Interlocked.Exchange(ref _start, null);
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
