using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Contracts = Elsa.Activities;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>Supplies the engine services selected for one activity invocation through its constructor.</summary>
internal sealed class RegisteredActivationServices(IServiceProvider services, WorkflowStateActivation? state, Native.NativeHostedCall call)
    : IKeyedServiceProvider, IServiceProviderIsKeyedService, IDisposable
{
    private readonly InvocationScripts? _scripts = call.UsesScripts ? new(call) : null;
    private WorkflowStateActivation? _state = state;

    object? IServiceProvider.GetService(Type serviceType)
    {
        if (serviceType == typeof(Contracts.IActivityWorkflowState)) return Volatile.Read(ref _state);
        if (serviceType == typeof(Native.INativeScripts) && _scripts is not null) return _scripts;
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

    bool IServiceProviderIsService.IsService(Type serviceType) => serviceType == typeof(Contracts.IActivityWorkflowState)
        ? Volatile.Read(ref _state) is not null
        : serviceType == typeof(Native.INativeScripts) && _scripts is not null ||
          services.GetRequiredService<IServiceProviderIsService>().IsService(serviceType);

    bool IServiceProviderIsKeyedService.IsKeyedService(Type serviceType, object? serviceKey) =>
        services.GetRequiredService<IServiceProviderIsKeyedService>().IsKeyedService(serviceType, serviceKey);

    public void Dispose()
    {
        Interlocked.Exchange(ref _state, null)?.Dispose();
        _scripts?.Dispose();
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
