using Elsa.Actors.Durable;

namespace Elsa.Actors.SampleActors;

public sealed record SampleSend(TimeSpan? Delay = null, StartSpec? Start = null, long? TargetCreation = null, long? DueAt = null)
{
    internal SendOptions Options => new(Delay, Start, TargetCreation, DueAt);
    public static string? EventWait(Message message) => EventRouting.Delivered(message)?.Wait;
}
