namespace Elsa.Endurance.Orders;

/// <summary>
/// One outside effect of a workflow: a request that reached the receiver. Elsa may send it again with the same
/// <paramref name="Key"/>, and that is still the same effect.
/// </summary>
/// <param name="Receipt">What the receiver answered. Later steps send it back, which shows what the workflow remembers.</param>
internal sealed record Effect(string Step, string Key, string Content, string Receipt, bool Accepted, DateTimeOffset FirstSeen)
{
    public int Deliveries { get; set; } = 1;

    public DateTimeOffset LastSeen { get; set; } = FirstSeen;

    public bool ContentChanged { get; set; }
}
