using System.ComponentModel;
using System.Text.Json;
using Elsa.Activities;
using Elsa.PacedCalls.Core;
using Elsa.Serialization.Core;

namespace Elsa.PacedCalls;

/// <summary>
/// Hands a call over and waits for its final result, however long that takes. The module sends the call when the endpoint
/// can take it, together with the calls of all other workflows. One run can wait for 64 calls at the same time.
/// </summary>
[Activity(ActivityType, Icon = "Gauge"), Category("Paced calls")]
[ActivityOutcome(nameof(PacedCallOutcome.Accepted))]
[ActivityOutcome(nameof(PacedCallOutcome.Rejected))]
[ActivityOutcome(nameof(PacedCallOutcome.GaveUp))]
[ActivityOutcome(nameof(PacedCallOutcome.Unknown))]
[RefusesSecretBinding(nameof(Endpoint), SecretBindingRefusalReason.PersistedByActivity)]
[RefusesSecretBinding(nameof(Request), SecretBindingRefusalReason.PersistedByActivity)]
public sealed class SendPacedCall(PacedEndpoints endpoints) : StatefulActivity<PacedCallResult, SendPacedCallState, JsonElement?>
{
    public const string ActivityType = "Elsa.SendPacedCall";
    internal const string KeyPrefix = "paced-call";
    internal static readonly JobType<CallToHandOver, HandOverResult> HandOver = new("paced-call.hand-over");

    // The time counts while no host runs too, and at its end the workflow fails. The job itself gives up on the store much sooner, and asks again.
    private static readonly TimeSpan LongestHandOver = TimeSpan.FromDays(1);

    /// <summary>The name of an endpoint that the host has set up.</summary>
    [ActivityInput, Required] public string Endpoint { get; set; } = "";

    /// <summary>What to send. It is stored until the result is in.</summary>
    [ActivityInput(DefaultValue = "{}", DefaultSyntax = "Object")]
    public JsonElement Request { get; set; } = JsonSerializer.SerializeToElement(new { }, JsonBaseline.Options);

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, JsonElement? start)
    {
        if (endpoints.Find(Endpoint) is null)
            return new(Fault("paced-call.unknown-endpoint", $"This host has no endpoint '{Endpoint}' for paced calls."));

        var id = JsonHashInput.Hash(new[] { KeyPrefix, context.RunId, context.EffectKey });
        return new(WaitForHandOver(new(id, Endpoint, Request.GetRawText())));
    }

    protected override ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, SendPacedCallState state, JsonElement? payload)
    {
        if (state.ToHandOver is { } call)
            return new(HandOver.ReadResult(payload) switch
            {
                HandOverResult.Done => Suspend(new(null), Wait.On(EventKey(call.Id))),
                HandOverResult.TryAgain => WaitForHandOver(call),
                _ => Fault("paced-call.not-handed-over", "The call could not be handed over.")
            });

        return new(payload?.Deserialize<PacedCallResult>(JsonBaseline.Options) is { } result
            ? Complete(result, result.Outcome.ToString())
            : Fault("paced-call.no-result", "The event for this call holds no result."));
    }

    internal static string EventKey(string callId) => $"{KeyPrefix}:{callId}";

    private static ActivityTransition WaitForHandOver(CallToHandOver call) =>
        Suspend(new(call), Wait.ForJob(HandOver, call, LongestHandOver, opensTrackedWait: true));
}

/// <summary>What the activity keeps while it waits.</summary>
/// <param name="ToHandOver">The call, until it is handed over.</param>
public sealed record SendPacedCallState(CallToHandOver? ToHandOver);

public sealed record CallToHandOver(string Id, string Endpoint, string Request)
{
    /// <summary>For logs, so without the request.</summary>
    public override string ToString() => $"Call {Id} to {Endpoint}";
}

/// <summary>How a call ended.</summary>
/// <param name="Response">What the endpoint answered, for an accepted or rejected call.</param>
/// <param name="Reason">Why the call was not accepted.</param>
/// <param name="Attempts">How often the call was sent.</param>
/// <param name="MayHaveArrived">Whether an attempt got no answer, so the endpoint may have acted on it.</param>
public sealed record PacedCallResult(PacedCallOutcome Outcome, string? Response, string? Reason, int Attempts, bool MayHaveArrived)
{
    /// <summary>For logs, so without the response.</summary>
    public override string ToString() => Reason is null ? $"{Outcome}" : $"{Outcome}: {Reason}";
}

internal enum HandOverResult
{
    /// <summary>Not a call that this wait can hand over.</summary>
    Refused,
    Done,
    TryAgain
}
