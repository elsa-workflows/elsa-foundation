namespace Elsa.Integrations.Sdk.Delivery;

/// <summary>The outcomes of an activity that offers <see cref="UncertainDelivery"/>.</summary>
public static class DeliveryOutcomes
{
    public const string Done = "Done";

    /// <summary>The message may have arrived. Elsa doesn't send it again by itself.</summary>
    public const string Unknown = "Unknown";
}
