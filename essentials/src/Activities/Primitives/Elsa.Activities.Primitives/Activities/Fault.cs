extern alias ActivityContracts;

using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Registered = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Primitives.Activities;

/// <summary>
/// Returns a deliberate typed fault. The runtime commits its normalized fault record and blocking
/// incident without exposing exception control flow to the activity author or host caller.
/// </summary>
/// <remarks>
/// The four inputs mirror Elsa 3's <c>Fault</c> so a ported graph can classify a fault the same way
/// (#1117). <see cref="Code"/> becomes the durable record's fault code; <see cref="Category"/> and
/// <see cref="FaultType"/> ride as classification metadata on the same record. All four are optional:
/// leaving them unset reproduces the previous behaviour exactly — code <c>workflow.fault</c>, the generic
/// message, and no classification.
/// </remarks>
[RefusesSecretBinding("code", SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding("message", SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding("category", SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding("faultType", SecretBindingRefusalReason.EchoedToOutput)]
[Activity("Elsa.Fault", Icon = "TriangleAlert")]
// ReplaySafe (#2581): the body builds the same fault from the same inputs and performs no I/O. The
// incident it causes is committed by the mandatory IncidentRecorded boundary after the body, not by the body.
// ADR 0093 (spec 1230): meets C1-C10; C7/C8: returns a fault built from its inputs, no external effect.
[BackgroundExecutionSafe]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class Fault : Activity<ActivityUnit>, Registered.IActivity
{
    /// <summary>The fault code used when <see cref="Code"/> is unset.</summary>
    public const string DefaultCode = "workflow.fault";

    /// <summary>The fault message used when <see cref="Message"/> is unset.</summary>
    public const string DefaultMessage = "The workflow faulted.";

    /// <summary>The fault code recorded on the incident. Defaults to <see cref="DefaultCode"/> when unset.</summary>
    [ActivityInput(Key = "code", Order = 0)]
    [Registered.ActivityInput(Key = "code")]
    public string? Code { get; set; }

    /// <summary>The fault message recorded on the incident. Defaults to <see cref="DefaultMessage"/> when unset.</summary>
    [ActivityInput(Key = "message", Order = 10)]
    [Registered.ActivityInput(Key = "message")]
    public string? Message { get; set; }

    /// <summary>An optional classification for the fault, recorded as fault metadata.</summary>
    [ActivityInput(Key = "category", Order = 20)]
    [Registered.ActivityInput(Key = "category")]
    public string? Category { get; set; }

    /// <summary>An optional fault type naming the family this fault belongs to, recorded as fault metadata.</summary>
    [ActivityInput(Key = "faultType", Order = 30)]
    [Registered.ActivityInput(Key = "faultType")]
    public string? FaultType { get; set; }

    /// <summary>Returns a non-retryable fault using the hydrated inputs and defaults for blank code or message values.</summary>
    protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(ActivityTransition.Fault<ActivityUnit>(new ActivityFault(
            Coalesce(Code, DefaultCode),
            Coalesce(Message, DefaultMessage),
            isRetryable: false,
            category: Category,
            faultType: FaultType)));

    ValueTask<Registered.ActivityTransition> Registered.IActivity.ExecuteAsync(Registered.ActivityExecutionContext context) =>
        ValueTask.FromResult(new Registered.ActivityTransition(Registered.ActivityTransitionKind.Fault,
            Fault: new Registered.ActivityFault(Coalesce(Code, DefaultCode), Coalesce(Message, DefaultMessage),
                category: Category, faultType: FaultType)));

    private static string Coalesce(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}
