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

namespace Elsa.Activities.Scheduling.Activities;

/// <summary>
/// Suspends one typed invocation for a relative duration and completes when its durable timer fires.
/// Workflow data is a plain hydrated property; timer services are constructor-injected into each
/// transient activation.
/// </summary>
/// <remarks>
/// The timer is persisted before the suspension transition is returned. Its deterministic identity makes
/// retry idempotent, while the activity state and trigger registration are committed atomically by the
/// runtime after this method returns.
/// </remarks>
[RefusesSecretBinding(nameof(Duration), SecretBindingRefusalReason.PersistedByActivity)]
[ActivityOutcome("Done")]
[Activity(ActivityType, Icon = Icon)]
[Contracts.WaitsOnTimerOnly]
[Contracts.LegacyWaitCheckpoint(Delay.ActivityType, null, "Kernel.Native.Delay", readsVersionZeroState: true)]
public sealed class Delay(IDurableTimerScheduler? scheduler = null, TimeProvider? timeProvider = null) :
    StatefulActivity<ActivityUnit, DelayState, DurableTimerElapsed>, Contracts.IStatefulActivity
{
    public const string TimerTriggerProviderId = "provider.durable-timer";
    private const string ActivityType = "Elsa.Delay";
    private const string Icon = "Hourglass";
    private const string ResumeTargetId = "resume-target:durable-timer";

    /// <summary>The relative duration to suspend for, measured from the initial attempt.</summary>
    [ActivityInput(Key = "Duration", DefaultValue = "00:00:00", DefaultSyntax = "Literal")]
    [Contracts.ActivityInput]
    public TimeSpan Duration { get; set; }

    internal static Contracts.ActivityRegistration Register(IServiceProvider services)
    {
        var type = typeof(Delay);
        var duration = TypeReferenceFactory.FromClrType(typeof(TimeSpan), TypeAliasConvention.CanonicalAlias);
        var result = TypeReferenceFactory.FromClrType(typeof(ActivityUnit), TypeAliasConvention.CanonicalAlias);
        var input = new Contracts.ActivityInputDescriptor(nameof(Duration), duration.Alias, Required: false)
        {
            CollectionKind = duration.CollectionKind.ToString(),
            DisplayName = nameof(Duration),
            DefaultValue = JsonSerializer.SerializeToElement("00:00:00"),
            DefaultSyntax = "Literal",
            SecretBindingRefusal = Contracts.SecretBindingRefusalReason.PersistedByActivity
        };
        var descriptor = new Contracts.ActivityDescriptor(ActivityType, ActivityTypeMetadata.GetRegisteredVersion(type),
            Contracts.ActivityKind.Waiting, [input], [], ["Done"], [], Structure: null, IsTrigger: false,
            Contracts.SideEffectProfile.External, EffectFree: false, WaitsOnTimerOnly: true, Background: null,
            new Contracts.ActivityPresentation(nameof(Delay), Icon: Icon))
        {
            Result = new Contracts.ActivityResultDescriptor(result.Alias, result.CollectionKind.ToString())
        };
        var capabilities = services.GetService<IRuntimeActivityCapabilities>();
        var composition = new Contracts.ActivityRuntimeCapabilities(capabilities?.Schedules ?? true, capabilities?.Timers ?? true,
            capabilities?.Children ?? true, capabilities?.RequestEndpoints ?? true);
        return new(type, descriptor, composition,
            static selected => selected.Timers ? null : "Delay is unavailable on this host. Wait for an event or an HTTP request instead.",
            static scope => new Delay(scope.GetService<IDurableTimerScheduler>(), scope.GetService<TimeProvider>()));
    }

    int Contracts.IStatefulActivity.StateVersion => 1;

    ValueTask<Contracts.ActivityTransition> Contracts.IStatefulActivity.ExecuteAsync(Contracts.ActivityExecutionContext context, JsonElement? start) =>
        ValueTask.FromResult(Duration < TimeSpan.Zero
            ? new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Fault,
                Fault: new("delay.duration.invalid", "Delay requires a nonnegative duration."))
            : new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Suspend, State: JsonSerializer.SerializeToElement(true),
                Waits: [Contracts.Wait.For(Duration)]));

    ValueTask<Contracts.ActivityTransition> Contracts.IStatefulActivity.ResumeAsync(Contracts.ActivityExecutionContext context,
        JsonElement state, JsonElement? payload) =>
        ValueTask.FromResult(new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Complete,
            JsonSerializer.SerializeToElement(ActivityUnit.Value)));

    ValueTask<Contracts.ActivityTransition?> Contracts.IStatefulActivity.OnCancelled(Contracts.ActivityExecutionContext context, JsonElement state) =>
        ValueTask.FromResult<Contracts.ActivityTransition?>(null);

    JsonElement Contracts.IStatefulActivity.MigrateState(int fromVersion, JsonElement state)
    {
        if (fromVersion == 1)
            return state;
        // The Native wait stored the duration; the already-issued timer supplies the deadline.
        if (fromVersion == 0 && state.ValueKind == JsonValueKind.Object &&
            state.TryGetProperty("Milliseconds", out var duration) &&
            duration.ValueKind == JsonValueKind.Number && duration.TryGetInt64(out _))
            return JsonSerializer.SerializeToElement(true);
        throw new Contracts.ActivityStateVersionException(fromVersion, 1);
    }

    protected override async ValueTask<ActivityTransition<ActivityUnit, DelayState>> ExecuteAsync(
        ActivityExecutionContext context)
    {
        var timers = scheduler ?? throw new InvalidOperationException("The legacy Delay runtime requires a durable timer scheduler.");
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow();
        var dueTime = Duration <= TimeSpan.Zero ? now : now + Duration;
        var timerId = DeriveTimerId(context.InvocationId);
        var trigger = new DurableTimerElapsed(timerId);
        var registration = new ActivityTriggerRegistration<DurableTimerElapsed>(
            ResumeTargetId,
            DurableTimerConstants.TimerStimulusType,
            timerId,
            ActivityTriggerDeduplicationMode.Once);

        await timers.ScheduleAsync(
            new DurableTimer(
                TimerId: timerId,
                WorkflowExecutionId: context.WorkflowExecutionId,
                StimulusType: DurableTimerConstants.TimerStimulusType,
                StimulusHash: timerId,
                DueTime: dueTime,
                CreatedAt: now,
                Input: Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(trigger),
                PayloadType: registration.PayloadType,
                ProviderId: TimerTriggerProviderId,
                ActivityExecutionId: context.InvocationId),
            context.CancellationToken);

        return Suspend(new DelayState(timerId), [registration]);
    }

    [ResumeTarget(ResumeTargetId)]
    protected override ValueTask<ActivityTransition<ActivityUnit, DelayState>> ResumeAsync(
        ActivityResumeContext<DelayState, DurableTimerElapsed> context)
    {
        if (!StringComparer.Ordinal.Equals(context.State.TimerId, context.Trigger.TimerId))
            throw new InvalidOperationException("The delivered durable timer does not match the committed delay state.");

        return ValueTask.FromResult(Complete(ActivityUnit.Value));
    }

    private static string DeriveTimerId(string invocationId) => $"timer:{invocationId}";
}

/// <summary>The complete private state required to validate a resumed delay.</summary>
public sealed record DelayState(string TimerId);

/// <summary>The typed payload delivered by the durable timer provider.</summary>
public sealed record DurableTimerElapsed(string TimerId);
