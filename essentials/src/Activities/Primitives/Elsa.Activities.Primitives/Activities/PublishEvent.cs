using System.Text.Json;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Activities.Primitives.Activities;

/// <summary>
/// Publishes a named event and continues at once. It is the sending side of <see cref="Event"/>: one send starts every
/// published workflow that listens on the name and resumes every waiting catch.
/// </summary>
/// <remarks>
/// The event is an effect of the step, so the kernel commits it with the step and delivers it after that commit. A
/// nonblank <see cref="CorrelationId"/> narrows the send to waits that kept the same value (#1001) and becomes the
/// correlation id of every workflow the event starts (spec 1259). A null or blank value is a broadcast.
/// </remarks>
[RefusesSecretBinding(nameof(EventName), SecretBindingRefusalReason.PersistedByActivity)]
[RefusesSecretBinding(nameof(CorrelationId), SecretBindingRefusalReason.PersistedByActivity)]
[RefusesSecretBinding(nameof(Payload), SecretBindingRefusalReason.PersistedByActivity)]
[Activity(ActivityType, Icon = "Radio")]
[ActivityOutcome(ActivityOutcomes.Done)]
public sealed class PublishEvent : Activity<ActivityUnit>
{
    /// <summary>The stable activity type key (mirrors <see cref="Event.ActivityType"/>'s convention).</summary>
    public const string ActivityType = "Elsa.PublishEvent";

    /// <summary>The name of the event to publish. Required and non-blank.</summary>
    [ActivityInput(Key = nameof(EventName))]
    [Required]
    public string EventName { get; set; } = null!;

    /// <summary>
    /// An optional correlation id that scopes matching Event wait resumes; null or blank preserves broadcast delivery.
    /// A workflow the event starts gets it as its own correlation id.
    /// </summary>
    [ActivityInput(Key = nameof(CorrelationId))]
    public string? CorrelationId { get; set; }

    /// <summary>An optional stimulus payload delivered to started/resumed instances as their input.</summary>
    [ActivityInput(Key = nameof(Payload))]
    public JsonElement? Payload { get; set; }

    /// <summary>
    /// When true the event is scoped to the publishing instance (Elsa 3's <c>IsLocalEvent</c>, #1117): only
    /// same-name <see cref="Event"/> waits inside this workflow execution resume, and no published message-start
    /// trigger fires. Defaults to false — the broadcast send described above.
    /// </summary>
    [ActivityInput(Key = nameof(IsLocalEvent))]
    public bool IsLocalEvent { get; set; }

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        var correlation = EventTriggerIndex.NormalizeCorrelation(CorrelationId);
        var name = EventTriggerIndex.Key(EventName);
        return ValueTask.FromResult(Complete(ActivityUnit.Value)
            .With(new Effect.Publication(correlation is null ? name : EventTriggerIndex.Key(EventName, correlation), Payload)
            {
                LocalOnly = IsLocalEvent,
                Starts = correlation is null || IsLocalEvent ? null : new(name, correlation)
            }));
    }
}
