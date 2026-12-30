namespace Elsa.Integrations.Sdk.Delivery;

/// <summary>What an activity does when it can't tell whether its message was sent, after a crash or a lost answer.</summary>
public enum UncertainDelivery
{
    /// <summary>Sends the message again after a crash, so it can arrive twice. A lost answer is an ordinary fault, unless the client repeats the request.</summary>
    SendAgain,

    /// <summary>Doesn't send again. The activity faults, so that a person can check the message and retry or skip the activity.</summary>
    Fail,

    /// <summary>Doesn't send again. The activity completes with <see cref="DeliveryOutcomes.Unknown"/>, and the workflow goes on from there.</summary>
    ContinueAsUnknown
}
