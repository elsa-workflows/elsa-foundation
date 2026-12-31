using Elsa.AI.Core.Context;

namespace Elsa.AI.Core.Turns;

/// <summary>The last disclosure history this turn verified as recorded.</summary>
internal sealed class AssistantDisclosureCheckpoint
{
    internal string? Fingerprint;
    internal IReadOnlyList<AssistantDisclosureSnapshot> History = [];
}
