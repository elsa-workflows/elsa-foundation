using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Services.Triggers;

/// <summary>
/// In-memory <see cref="IWorkflowTriggerBindingStore"/>, the default before a durable provider is
/// composed in. Suitable for tests and single-process hosts; a restart loses the trigger index, which
/// is why production hosts swap in the durable store.
/// </summary>
public sealed class InMemoryWorkflowTriggerBindingStore : IWorkflowTriggerBindingStore, IInMemoryActivationProjection
{
    private const string ProjectionName = "trigger-binding";
    private readonly object _syncRoot = new();
    private readonly Dictionary<string, WorkflowTriggerBinding> _bindings = new(StringComparer.Ordinal);
    private readonly InMemoryActivationProjectionStates _activations = new();

    public ValueTask PrepareActivationAsync(
        string activationId,
        IReadOnlyCollection<WorkflowTriggerBinding> bindings,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activationId);
        ArgumentNullException.ThrowIfNull(bindings);
        cancellationToken.ThrowIfCancellationRequested();
        ValidateActivationBindings(activationId, bindings);

        lock (_syncRoot)
        {
            _activations.Prepare(activationId, ProjectionName);
            RemoveByActivation(activationId);
            foreach (var binding in bindings)
            {
                var prepared = binding with { IsActive = false };
                _bindings[prepared.TriggerBindingId] = prepared;
            }
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<WorkflowTriggerBinding>> ListByActivationAsync(string activationId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activationId);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
            return ValueTask.FromResult<IReadOnlyList<WorkflowTriggerBinding>>(_bindings.Values
                .Where(binding => StringComparer.Ordinal.Equals(binding.ActivationId, activationId))
                .OrderBy(binding => binding.TriggerBindingId, StringComparer.Ordinal)
                .ToArray());
    }

    public ValueTask ActivateAsync(
        string activationId,
        string? replacedActivationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activationId);
        if (replacedActivationId is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(replacedActivationId);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
            Switch(activationId, replacedActivationId);

        return ValueTask.CompletedTask;
    }

    object IInMemoryActivationProjection.SyncRoot => _syncRoot;

    WorkflowActivationProjectionState IInMemoryActivationProjection.State(string activationId) => _activations.Find(activationId);

    void IInMemoryActivationProjection.CheckSwitch(string activationId, string? replacedActivationId) =>
        _activations.NeedsSwitch(activationId, replacedActivationId, ProjectionName);

    void IInMemoryActivationProjection.Delete(string activationId) => Delete(activationId);

    void IInMemoryActivationProjection.Switch(string activationId, string? replacedActivationId) => Switch(activationId, replacedActivationId);

    private void Switch(string activationId, string? replacedActivationId)
    {
        if (!_activations.Activate(activationId, replacedActivationId, ProjectionName))
            return;

        SetRowsActive(activationId, true);
        if (replacedActivationId is not null && !StringComparer.Ordinal.Equals(replacedActivationId, activationId))
            SetRowsActive(replacedActivationId, false);
    }

    private void Delete(string activationId)
    {
        RemoveByActivation(activationId);
        _activations.Remove(activationId);
    }

    public ValueTask<WorkflowActivationProjectionState> FindActivationStateAsync(
        string activationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activationId);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            return ValueTask.FromResult(_activations.Find(activationId));
        }
    }

    public ValueTask DeleteByActivationAsync(string activationId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activationId);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
            Delete(activationId);

        return ValueTask.CompletedTask;
    }

    private static void ValidateActivationBindings(
        string activationId,
        IReadOnlyCollection<WorkflowTriggerBinding> bindings)
    {
        foreach (var binding in bindings)
        {
            ArgumentNullException.ThrowIfNull(binding);
            WorkflowTriggerBinding.ValidateId(binding.TriggerBindingId);
            if (!StringComparer.Ordinal.Equals(binding.ActivationId, activationId))
                throw new ArgumentException($"Binding '{binding.TriggerBindingId}' does not belong to activation '{activationId}'.", nameof(bindings));
            ArgumentException.ThrowIfNullOrWhiteSpace(binding.SlotId);
        }
    }

    private void SetRowsActive(string activationId, bool isActive)
    {
        foreach (var binding in _bindings.Values
                     .Where(binding => StringComparer.Ordinal.Equals(binding.ActivationId, activationId))
                     .ToArray())
            _bindings[binding.TriggerBindingId] = binding with { IsActive = isActive };
    }

    private void RemoveByActivation(string activationId)
    {
        foreach (var bindingId in _bindings.Values
                     .Where(binding => StringComparer.Ordinal.Equals(binding.ActivationId, activationId))
                     .Select(binding => binding.TriggerBindingId)
                     .ToArray())
            _bindings.Remove(bindingId);
    }
}
