using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Activities.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>Exposes just the state staged by this invocation to the registration's constructor.</summary>
internal sealed class WorkflowStateActivation(IServiceProvider services, Native.INativeStepState state)
    : IKeyedServiceProvider, IServiceProviderIsKeyedService, IActivityWorkflowState, IStepWorkflowState, IDisposable
{
    private readonly object _gate = new();
    private Native.INativeStepState? _state = state;
    private string? _refusal;

    internal const string RefusedCode = "workflow.state.refused";
    internal string? Refusal { get { lock (_gate) return _refusal; } }
    bool IStepWorkflowState.HasReadProtectedValue => false;

    object? IServiceProvider.GetService(Type serviceType)
    {
        if (serviceType == typeof(IActivityWorkflowState))
        {
            lock (_gate) return _state is null ? null : this;
        }
        var service = services.GetService(serviceType);
        return service switch
        {
            IServiceProviderIsKeyedService when serviceType == typeof(IServiceProviderIsKeyedService) => this,
            IServiceProviderIsService when serviceType == typeof(IServiceProviderIsService) => this,
            _ => service
        };
    }

    object? IKeyedServiceProvider.GetKeyedService(Type serviceType, object? serviceKey) =>
        services.GetKeyedService(serviceType, serviceKey);

    object IKeyedServiceProvider.GetRequiredKeyedService(Type serviceType, object? serviceKey) =>
        services.GetRequiredKeyedService(serviceType, serviceKey);

    bool IServiceProviderIsService.IsService(Type serviceType)
    {
        if (serviceType == typeof(IActivityWorkflowState))
        {
            lock (_gate) return _state is not null;
        }
        return services.GetRequiredService<IServiceProviderIsService>().IsService(serviceType);
    }

    bool IServiceProviderIsKeyedService.IsKeyedService(Type serviceType, object? serviceKey) =>
        services.GetRequiredService<IServiceProviderIsKeyedService>().IsKeyedService(serviceType, serviceKey);

    public bool TryGetOutput(string name, out JsonElement value)
    {
        lock (_gate)
        {
            if (Current.TryGetOutput(RequireName(name), out var output))
            {
                value = JsonSerializer.SerializeToElement(output);
                return true;
            }
            value = default;
            return false;
        }
    }

    public void SetOutput(string name, JsonElement value)
    {
        lock (_gate)
        {
            var current = Current;
            var key = RequireName(name);
            JsonNode? output;
            const string invalidOutput = "A workflow output requires a usable JSON value, which may be explicit null.";
            try
            {
                if (value.ValueKind == JsonValueKind.Undefined) throw Refuse(invalidOutput);
                output = JsonNode.Parse(value.GetRawText());
            }
            catch (Exception error) when (error is ObjectDisposedException or JsonException)
            {
                throw Refuse(invalidOutput);
            }
            current.SetOutput(key, output);
        }
    }

    public string? CorrelationId
    {
        get { lock (_gate) return Current.CorrelationId; }
        set { lock (_gate) Current.CorrelationId = Normalize(value); }
    }

    public string? InstanceName
    {
        get { lock (_gate) return Current.InstanceName; }
        set { lock (_gate) Current.InstanceName = Normalize(value); }
    }

    public void Dispose()
    {
        lock (_gate) _state = null;
    }

    private Native.INativeStepState Current => _state ?? throw new InvalidOperationException("The workflow-state invocation has ended.");

    private string RequireName(string name) => string.IsNullOrWhiteSpace(name)
        ? throw Refuse("A workflow output name must contain a non-whitespace character.")
        : name;

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private InvalidOperationException Refuse(string reason)
    {
        _refusal ??= reason;
        return new InvalidOperationException(reason);
    }
}
