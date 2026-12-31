using Elsa.Events.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Events;
using Elsa.Workflows.Design.Validations.Core.Models;
using System.Collections.Concurrent;

namespace Elsa.Workflows.Design.Tests.Infrastructure;

/// <summary>
/// Captures every event the commands under test publish, inline and deferred alike and at once, so a test can assert on
/// them without waiting for a worker. A test plays a validator through <see cref="OnPublish"/>.
/// </summary>
public sealed class CapturingEventPublisher : IInlineEventPublisher, IDeferredEventPublisher
{
    private readonly ConcurrentQueue<IEvent> _events = new();

    public IReadOnlyList<IEvent> CapturedEvents => _events.ToArray();

    public T? LastOf<T>() where T : class, IEvent => _events.OfType<T>().LastOrDefault();

    /// <summary>
    /// Optional hook invoked on every <see cref="Publish"/> call before the event is enqueued.
    /// Tests use it to simulate validator contributions (e.g. add a <c>ValidationError</c> to
    /// an <c>DraftValidating</c> instance) without spinning up the full event pipeline +
    /// handler-invoker middleware.
    /// </summary>
    public Action<IEvent>? OnPublish { get; set; }

    /// <summary>
    /// Convenience: install an <see cref="OnPublish"/> hook that contributes <paramref name="error"/>
    /// onto every <c>DraftValidating</c> pass, simulating a validator that always emits it. Replaces
    /// the copy-pasted "if DraftValidating add ValidationError" lambda at each call site.
    /// </summary>
    public void ContributeError(ValidationError error) =>
        OnPublish = e =>
        {
            if (e is DraftValidating validating)
                validating.Errors.Add(error);
        };

    Task IInlineEventPublisher.Publish(IEvent @event, CancellationToken cancellationToken) => Capture(@event);

    Task IDeferredEventPublisher.Publish(IEvent @event, CancellationToken cancellationToken) => Capture(@event);

    private Task Capture(IEvent @event)
    {
        OnPublish?.Invoke(@event);
        _events.Enqueue(@event);
        return Task.CompletedTask;
    }
}
