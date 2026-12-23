extern alias ActivityContracts;

using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Primitives.Activities;

/// <summary>
/// A named-event trigger with a dual role, start trigger and mid-flow wait:
/// as a start trigger, the publish-time trigger extractor reads its <see cref="EventName"/> and records a
/// durable trigger binding keyed by the event's stimulus so the stimulus router starts a new instance when a
/// matching event arrives; scheduled mid-flow, it suspends with a typed trigger registration on the same
/// stimulus identity and completes when the named event is raised (the message/signal catch child for BPMN
/// intermediate catch events).
/// </summary>
/// <remarks>
/// <para>
/// Deliberately minimal: the trigger is keyed by event name plus an optional authored
/// correlation value, with no payload schema or filters. Whatever arrives with the event (a Publish Event payload, the
/// stimulus API's input, a test-run delivery, or nothing) is its payload: any JSON shape is accepted and handed on as
/// the <see cref="EventResult.Payload"/> output (#3107). On a mid-flow wait, a nonblank correlation is retained
/// as bookmark metadata so correlated delivery narrows resume fan-in; null or blank preserves broadcast behavior.
/// When a workflow is started by the event, the activity returns the event name and payload in one atomic result so
/// the run is observable.
/// </para>
/// <para>
/// Role selection mirrors <c>HttpEndpoint</c>: the activity completes when the run's start trigger delivery
/// targeted this node, or on direct invocation while <see cref="CanStartWorkflow"/> is <c>true</c> (the
/// default, preserving the activity's start-first identity). In every other case it suspends until the named
/// event stimulus resumes it. The cross-execution fan-in resume path is exercised through the stimulus
/// router against waiting bookmarks.
/// </para>
/// </remarks>
[RefusesSecretBinding(nameof(EventName), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(CorrelationId), SecretBindingRefusalReason.FixedAtPublish)]
[RefusesSecretBinding(nameof(CanStartWorkflow), SecretBindingRefusalReason.FixedAtPublish)]
[Activity(ActivityType, Icon = Icon)]
[TriggerActivity]
[Contracts.LegacyActivityCheckpoint(Event.ActivityType, Contracts.ActivityKind.Waiting, EventTriggerIndex.Namespace, "Kernel.Native.Event", readsVersionZeroState: true)]
public sealed class Event : StatefulTriggerActivity<EventResult, EventWaitState, EventReceived>, Contracts.IStatefulActivity
{
    /// <summary>The stable activity type key the trigger extractor's provider matches on.</summary>
    public const string ActivityType = "Elsa.Event";
    private const string Icon = "Bell";

    /// <summary>The activity-local resume-target id of the mid-flow wait path.</summary>
    public const string ResumeTargetId = "resume-target:event";

    /// <summary>The name of the event that starts (or resumes) the workflow. Drives the stimulus hash.</summary>
    [Contracts.ActivityInput(Key = nameof(EventName))]
    [ActivityInput(Key = nameof(EventName))]
    [Required]
    public string EventName { get; set; } = null!;

    /// <summary>
    /// An optional correlation value retained by mid-flow waits for exact resume matching. Null or blank keeps
    /// the wait unscoped; this does not filter start-trigger fan-out or introduce a separate correlation subsystem.
    /// </summary>
    [Contracts.ActivityInput(Key = nameof(CorrelationId))]
    [ActivityInput(Key = nameof(CorrelationId))]
    public string? CorrelationId { get; set; }

    /// <summary>
    /// Whether this node may start a workflow. Defaults to <c>true</c> (start-first identity); a mid-flow
    /// catch node sets it to <c>false</c> so a direct invocation waits instead of completing and the
    /// publish-time trigger extractor skips it.
    /// </summary>
    [Contracts.ActivityInput(Key = nameof(CanStartWorkflow))]
    [ActivityInput(Key = nameof(CanStartWorkflow), DisplayName = "Start new workflows", Description = "Allow matching events to start new workflow instances. When off, this activity can still wait for events in an existing workflow.", DefaultValue = "true")]
    public bool CanStartWorkflow { get; set; } = true;

    /// <summary>Optional passive deadline for a mid-flow wait; expiry does not wake or cancel it.</summary>
    [ActivityInput(Key = nameof(ExpiresAt), DisplayName = "Match deadline", Description = "Optional deadline for matching this wait. Expiry does not wake, time out or cancel the activity.")]
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>Reads the same deadline input before conversion so an invalid runtime value receives the Event fault.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Contracts.ActivityInput(Key = nameof(ExpiresAt))]
    public JsonElement? RegisteredMatchDeadline { get; set; }

    internal static Contracts.ActivityRegistration Register()
    {
        var type = typeof(Event);
        var result = TypeReferenceFactory.FromClrType(typeof(EventResult), TypeAliasConvention.CanonicalAlias);
        var inputs = new Contracts.ActivityInputDescriptor[]
        {
            Input<string>(nameof(EventName), required: true),
            Input<string>(nameof(CorrelationId), nullable: true),
            Input<bool>(nameof(CanStartWorkflow)) with
            {
                DisplayName = "Start new workflows",
                Description = "Allow matching events to start new workflow instances. When off, this activity can still wait for events in an existing workflow.",
                DefaultValue = JsonSerializer.SerializeToElement(true)
            },
            Input<DateTimeOffset?>(nameof(ExpiresAt), nullable: true) with
            {
                DisplayName = "Match deadline",
                Description = "Optional deadline for matching this wait. Expiry does not wake, time out or cancel the activity.",
                SecretBindingRefusal = null
            }
        };
        var outputs = new Contracts.ActivityOutputDescriptor[]
        {
            Output<string>("Result", "eventName", nameof(EventResult.EventName), required: true, nullable: true),
            Output<JsonElement?>("Payload", "payload", nameof(EventResult.Payload), required: false, nullable: true)
        };
        var descriptor = new Contracts.ActivityDescriptor(ActivityType, ActivityTypeMetadata.GetRegisteredVersion(type),
            Contracts.ActivityKind.Waiting, inputs, outputs, [], [], Structure: null, IsTrigger: true, Contracts.SideEffectProfile.External,
            EffectFree: false, WaitsOnTimerOnly: false, Background: null, new Contracts.ActivityPresentation(nameof(Event), Icon: Icon))
        {
            Result = new Contracts.ActivityResultDescriptor(result.Alias, result.CollectionKind.ToString())
        };
        return new(type, descriptor, static _ => new Event(), keyPrefix: EventTriggerIndex.Namespace);

        static Contracts.ActivityInputDescriptor Input<T>(string key, bool required = false, bool nullable = false)
        {
            var reference = TypeReferenceFactory.FromClrType(typeof(T), TypeAliasConvention.CanonicalAlias);
            return new(key, reference.Alias, required)
            {
                CollectionKind = reference.CollectionKind.ToString(),
                DisplayName = key,
                IsNullable = nullable,
                SecretBindingRefusal = Contracts.SecretBindingRefusalReason.FixedAtPublish
            };
        }

        static Contracts.ActivityOutputDescriptor Output<T>(string key, string path, string name, bool required, bool nullable = false)
        {
            var reference = TypeReferenceFactory.FromClrType(typeof(T), TypeAliasConvention.CanonicalAlias);
            return new(key, reference.Alias, path, required)
            {
                CollectionKind = reference.CollectionKind.ToString(),
                DisplayName = name,
                IsNullable = nullable
            };
        }
    }

    protected override ValueTask<ActivityTransition<EventResult, EventWaitState>> ExecuteAsync(
        ActivityStartContext<EventReceived> context)
    {
        if (ShouldComplete(context))
            return ValueTask.FromResult(Complete(new EventResult(EventName, context.TryGetTrigger(out var trigger) ? trigger.Payload : null)));

        var correlationId = EventTriggerIndex.NormalizeCorrelation(CorrelationId);
        var metadata = correlationId is null
            ? null
            : new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [RuntimeMetadataKeys.CorrelationId] = correlationId
            };
        var registration = new ActivityTriggerRegistration<EventReceived>(
            ResumeTargetId,
            EventStimulus.StimulusType,
            EventStimulus.Hash(EventName),
            metadata: metadata) { ExpiresAt = ExpiresAt };
        return ValueTask.FromResult(Suspend(new EventWaitState(EventName), [registration]));
    }

    [ResumeTarget(ResumeTargetId)]
    protected override ValueTask<ActivityTransition<EventResult, EventWaitState>> ResumeAsync(
        ActivityResumeContext<EventWaitState, EventReceived> context) =>
        ValueTask.FromResult(Complete(new EventResult(context.State.EventName, context.Trigger.Payload)));

    int Contracts.IStatefulActivity.StateVersion => 1;

    ValueTask<Contracts.ActivityTransition> Contracts.IStatefulActivity.ExecuteAsync(
        Contracts.ActivityExecutionContext context, JsonElement? start)
    {
        if (CanStartWorkflow && start.HasValue)
            return ValueTask.FromResult(CompleteRegistered(EventName, start));

        var deadline = ExpiresAt;
        if (RegisteredMatchDeadline is { } raw)
        {
            deadline = null;
            if (raw.ValueKind != JsonValueKind.Null)
            {
                if (raw.ValueKind != JsonValueKind.String || !raw.TryGetDateTimeOffset(out var value))
                    return ValueTask.FromResult(new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Fault,
                        Fault: new("event.deadline-invalid", $"The match deadline '{raw.GetRawText()}' is not a date and time.")));
                deadline = value;
            }
        }

        var correlation = EventTriggerIndex.NormalizeCorrelation(CorrelationId);
        var broadcast = Contracts.Wait.On(EventTriggerIndex.Key(EventName), matchStamp: null, matchDeadline: deadline);
        Contracts.Wait[] waits = correlation is null ? [broadcast] :
            [broadcast, Contracts.Wait.On(EventTriggerIndex.Key(EventName, correlation), matchStamp: null, matchDeadline: deadline)];
        return ValueTask.FromResult(new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Suspend,
            State: JsonSerializer.SerializeToElement(new EventWaitState(EventName)), Waits: waits));
    }

    ValueTask<Contracts.ActivityTransition> Contracts.IStatefulActivity.ResumeAsync(
        Contracts.ActivityExecutionContext context, JsonElement state, JsonElement? payload) =>
        ValueTask.FromResult(CompleteRegistered(state.Deserialize<EventWaitState>()!.EventName, payload));

    ValueTask<Contracts.ActivityTransition?> Contracts.IStatefulActivity.OnCancelled(
        Contracts.ActivityExecutionContext context, JsonElement state) =>
        ValueTask.FromResult<Contracts.ActivityTransition?>(null);

    JsonElement Contracts.IStatefulActivity.MigrateState(int fromVersion, JsonElement state) =>
        fromVersion is 0 or 1 ? state : throw new Contracts.ActivityStateVersionException(fromVersion, 1);

    private static Contracts.ActivityTransition CompleteRegistered(string name, JsonElement? payload) =>
        new(Contracts.ActivityTransitionKind.Complete,
            JsonSerializer.SerializeToElement(new { eventName = name, payload }), ActivityOutcomes.Done);

    private bool ShouldComplete(ActivityStartContext<EventReceived> context)
    {
        if (!context.IsDirectInvocation)
            return context.IsTriggerDelivery;

        return CanStartWorkflow;
    }
}

/// <summary>The atomic result produced when a named event starts or resumes a workflow.</summary>
public sealed record EventResult
{
    public EventResult(string eventName, JsonElement? payload = null)
    {
        EventName = eventName;
        Payload = payload;
    }

    /// <summary>The routed event name.</summary>
    [Output(Key = "Result", Path = "eventName")]
    public string EventName { get; }

    /// <summary>The payload delivered with the event, unchanged; null when the event carried none.</summary>
    [Output(Key = "Payload", Path = "payload", IsRequired = false)]
    public JsonElement? Payload { get; }
}

/// <summary>The complete private state of a mid-flow event wait.</summary>
public sealed record EventWaitState(string EventName);

/// <summary>
/// The typed trigger delivered when a matching named event resumes a waiting <see cref="Event"/> or starts a workflow
/// at one: the event's payload. Its JSON form is the payload itself, so any delivered JSON value, <c>null</c> included,
/// reads as a trigger. The event's name is not part of it; a wait keeps its own in <see cref="EventWaitState"/>.
/// </summary>
[JsonConverter(typeof(EventReceivedJsonConverter))]
public sealed record EventReceived(JsonElement? Payload = null);

/// <summary>Reads any JSON value as an <see cref="EventReceived"/> payload and writes the payload back unchanged.</summary>
internal sealed class EventReceivedJsonConverter : JsonConverter<EventReceived>
{
    public override bool HandleNull => true;

    public override EventReceived Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return new EventReceived();

        using var document = JsonDocument.ParseValue(ref reader);
        return new EventReceived(document.RootElement.Clone());
    }

    public override void Write(Utf8JsonWriter writer, EventReceived value, JsonSerializerOptions options)
    {
        if (value?.Payload is { ValueKind: not (JsonValueKind.Undefined or JsonValueKind.Null) } payload)
            JsonSerializer.Serialize(writer, payload, options);
        else
            writer.WriteNullValue();
    }
}
