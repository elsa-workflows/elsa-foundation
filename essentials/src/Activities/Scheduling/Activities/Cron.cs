extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Scheduling.Activities;

/// <summary>
/// A recurring cron start trigger. Authored as a start trigger, it starts a <i>new</i> workflow instance
/// on each occurrence of its cron <see cref="Expression"/> — the calendar-aligned counterpart to
/// <see cref="Timer"/> (a drift-tolerant "every N"). Publishing a workflow whose start trigger is a
/// <see cref="Cron"/> records both a trigger binding and a recurring schedule; the hosted recurring-trigger pump
/// starts an instance on each due occurrence.
/// </summary>
/// <remarks>
/// <para>
/// The <see cref="Expression"/> is an authored literal cron string, evaluated in UTC. Five fields use standard
/// cron; six or seven fields enable the seconds field. It is a literal because a start trigger's schedule is
/// fixed at publish time, before any run exists — an expression-bound value has nothing to schedule and fails
/// the publish.
/// </para>
/// <para>
/// Each occurrence is fired <b>at least once</b> and starts <b>one</b> run: a node that crashes or fails while firing
/// it leaves it to be fired again, and every fire of one occurrence converges on the run the first one started. A
/// pump that wakes after downtime fires the due occurrence once and moves on to the next one rather than replaying
/// the elapsed backlog. When a run is started by the schedule the activity surfaces the cron expression as its
/// result so the run is observable.
/// </para>
/// <para>
/// Scope note: this ships the START form only. Delivering per-fire start input (e.g. the scheduled instant) is a
/// named follow-up shared with the other start triggers ("activity trigger start-input delivery").
/// </para>
/// </remarks>
[RefusesSecretBinding(nameof(Expression), SecretBindingRefusalReason.FixedAtPublish)]
[Activity(ActivityType, Icon = Icon)]
[TriggerActivity]
[Contracts.LegacyActivityCheckpoint(Cron.ActivityType, Contracts.ActivityKind.Leaf, null, "Kernel.Native.Cron")]
public sealed class Cron : Activity<CronResult>, Contracts.IActivity
{
    /// <summary>The stable activity type key the trigger/schedule providers match on.</summary>
    public const string ActivityType = "Elsa.Cron";
    private const string Icon = "CalendarClock";

    /// <summary>
    /// The cron expression, as an authored literal (UTC). Five fields = standard cron; six/seven fields enable
    /// the seconds field. Drives the stimulus hash and the recurring schedule.
    /// </summary>
    [Contracts.ActivityInput(Key = nameof(Expression))]
    [ActivityInput(Key = nameof(Expression))]
    [Required]
    public string Expression { get; set; } = null!;

    internal static Contracts.ActivityRegistration Register(IServiceProvider services) =>
        SchedulingRegistration.RegisterRecurrence<Cron, CronResult>(services, ActivityType, Icon, nameof(Expression),
            resultPath: "expression", static _ => new Cron());

    protected override ValueTask<ActivityTransition<CronResult>> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(ActivityTransition.Complete(new CronResult(Expression)));

    ValueTask<Contracts.ActivityTransition> Contracts.IActivity.ExecuteAsync(Contracts.ActivityExecutionContext context) =>
        ValueTask.FromResult(new Contracts.ActivityTransition(Contracts.ActivityTransitionKind.Complete,
            JsonSerializer.SerializeToElement(new { expression = Expression }), "Done"));
}

/// <summary>The atomic result produced when a recurring cron schedule starts a workflow.</summary>
public sealed record CronResult(
    [property: Output(Key = "Result", Path = "expression")] string Expression);
