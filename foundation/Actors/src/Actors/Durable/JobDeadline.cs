using Elsa.Actors.Addressing;
using Elsa.Actors.Storage;

namespace Elsa.Actors.Durable;

internal sealed record JobDeadline([property: System.Text.Json.Serialization.JsonConverter(typeof(DurableKeyJson))] string Key)
{
    internal static string TimerId(string actor, long creation, long generation) =>
        FormattableString.Invariant($"{CreationAddress.Origin(actor, creation)}#job-deadline:{generation}");
}
