extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Primitives.Activities;

/// <summary>
/// The message send surface: publishes a named-event stimulus <b>durably-first</b> and continues
/// immediately (fire-and-continue). It is the sibling of <see cref="Event"/> — they share the exact
/// <see cref="EventStimulus"/> routing pair (type <c>"Event"</c>, name-only SHA-256 hash), so one send both
/// <b>starts</b> every published workflow whose message start listens on the name and <b>resumes</b> every waiting
/// catch (intermediate, boundary, event subprocess).
/// </summary>
/// <remarks>
/// <para>
/// Execution never calls the stimulus router. It validates the name, stages a publish request on the activity's own
/// commit through <see cref="IPublishStimulusStager"/>, and completes with the <c>Done</c> outcome. After the commit,
/// a post-commit intent handler routes the stimulus (<see cref="StimulusRoutingMode.StartAndResume"/>) with the
/// outbox's retry/poison discipline — so the send is durable and at-least-once, never lost on a crash between
/// completion and delivery.
/// </para>
/// <para>
/// A nonblank <see cref="CorrelationId"/> scopes resume fan-in to same-name Event waits that retained the same
/// authored value (#1001). A null or blank value preserves broadcast delivery. On the default (kernel) host a
/// correlated publish starts no workflow: Event starts listen on the event name alone (spec 1259).
/// <see cref="Payload"/> rides as the stimulus input the way the API dispatch surface carries one.
/// </para>
/// </remarks>
[RefusesSecretBinding(nameof(EventName), SecretBindingRefusalReason.PersistedByActivity)]
[RefusesSecretBinding(nameof(CorrelationId), SecretBindingRefusalReason.PersistedByActivity)]
[RefusesSecretBinding(nameof(Payload), SecretBindingRefusalReason.PersistedByActivity)]
[Activity(ActivityType, Icon = Icon)]
[ActivityOutcome(ActivityOutcomes.Done)]
public sealed class PublishEvent(IPublishStimulusStager stager) : Activity<ActivityUnit>, Contracts.IActivity
{
    /// <summary>The stable activity type key (mirrors <see cref="Event.ActivityType"/>'s convention).</summary>
    public const string ActivityType = "Elsa.PublishEvent";
    private const string Icon = "Radio";

    /// <summary>The name of the event to publish. Drives the stimulus hash; required and non-blank.</summary>
    [Contracts.ActivityInput(Key = nameof(EventName))]
    [ActivityInput(Key = nameof(EventName))]
    [Required]
    public string EventName { get; set; } = null!;

    /// <summary>
    /// An optional correlation id that scopes matching Event wait resumes; null or blank preserves broadcast delivery.
    /// On the default (kernel) host a correlated publish starts no workflow (spec 1259).
    /// </summary>
    [Contracts.ActivityInput(Key = nameof(CorrelationId))]
    [ActivityInput(Key = nameof(CorrelationId))]
    public string? CorrelationId { get; set; }

    /// <summary>An optional stimulus payload delivered to started/resumed instances as their input.</summary>
    [Contracts.ActivityInput(Key = nameof(Payload))]
    [ActivityInput(Key = nameof(Payload))]
    public JsonElement? Payload { get; set; }

    /// <summary>
    /// When true the event is scoped to the publishing instance (Elsa 3's <c>IsLocalEvent</c>, #1117): only
    /// same-name <see cref="Event"/> waits inside this workflow execution resume, and no published message-start
    /// trigger fires. Defaults to false — the broadcast send described above.
    /// </summary>
    [Contracts.ActivityInput(Key = nameof(IsLocalEvent))]
    [ActivityInput(Key = nameof(IsLocalEvent))]
    public bool IsLocalEvent { get; set; }

    internal static Contracts.ActivityRegistration Register()
    {
        var type = typeof(PublishEvent);
        var unit = TypeReferenceFactory.FromClrType(typeof(ActivityUnit), TypeAliasConvention.CanonicalAlias);
        var descriptor = new Contracts.ActivityDescriptor(ActivityType, ActivityTypeMetadata.GetRegisteredVersion(type),
            Contracts.ActivityKind.Leaf,
            [
                Input<string>(nameof(EventName), required: true),
                Input<string>(nameof(CorrelationId), nullable: true),
                Input<JsonElement?>(nameof(Payload), nullable: true),
                Input<bool>(nameof(IsLocalEvent), persists: false)
            ], [], [ActivityOutcomes.Done], [], Structure: null, IsTrigger: false, Contracts.SideEffectProfile.External,
            EffectFree: false, WaitsOnTimerOnly: false, Background: null, new Contracts.ActivityPresentation(nameof(PublishEvent), Icon: Icon))
        {
            Result = new Contracts.ActivityResultDescriptor(unit.Alias, unit.CollectionKind.ToString())
        };
        return new(type, descriptor, static scope => new PublishEvent(scope.GetRequiredService<IPublishStimulusStager>()),
            keyPrefix: EventTriggerIndex.Namespace);

        static Contracts.ActivityInputDescriptor Input<T>(string key, bool required = false, bool nullable = false, bool persists = true)
        {
            var reference = TypeReferenceFactory.FromClrType(typeof(T), TypeAliasConvention.CanonicalAlias);
            return new(key, reference.Alias, required)
            {
                DisplayName = key,
                CollectionKind = reference.CollectionKind.ToString(),
                IsNullable = nullable,
                SecretBindingRefusal = persists ? Contracts.SecretBindingRefusalReason.PersistedByActivity : null
            };
        }
    }

    protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context)
    {
        var eventName = EventName?.Trim();
        if (string.IsNullOrWhiteSpace(eventName))
            throw new InvalidOperationException("PublishEvent requires a non-blank EventName.");

        var correlationId = EventTriggerIndex.NormalizeCorrelation(CorrelationId);
        stager.StagePublishStimulus(new PublishStimulusRequest(
            context.WorkflowExecutionId,
            context.InvocationId,
            eventName,
            correlationId,
            Payload,
            IsLocalEvent));

        return ValueTask.FromResult(ActivityTransition.Complete(ActivityUnit.Value));
    }

    ValueTask<Contracts.ActivityTransition> Contracts.IActivity.ExecuteAsync(Contracts.ActivityExecutionContext context)
    {
        var correlation = EventTriggerIndex.NormalizeCorrelation(CorrelationId);
        var key = correlation is null ? EventTriggerIndex.Key(EventName) : EventTriggerIndex.Key(EventName, correlation);
        return ValueTask.FromResult(new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Complete,
            JsonSerializer.SerializeToElement(ActivityUnit.Value), ActivityOutcomes.Done)
            .With(new Contracts.Effect.Publication(key, Payload) { LocalOnly = IsLocalEvent }));
    }
}
