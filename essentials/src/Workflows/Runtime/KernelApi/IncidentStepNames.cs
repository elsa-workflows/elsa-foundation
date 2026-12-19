namespace Elsa.Workflows.Runtime.KernelApi;

/// <summary>
/// Shows a step by the name its author gave it, beside its id, in the message of an incident a reader is served
/// (#6959). The kernel names a step by its node id, and the stored message keeps that: the names are frozen per source
/// reference and are no part of the executable, so they are added where the message is read.
/// </summary>
internal static class IncidentStepNames
{
    private const string Producer = "the result of '";

    /// <summary>
    /// <paramref name="message"/> with <c>'id'</c> shown as <c>'Name' (id)</c>, as a refusal at publication names a step,
    /// for the step that raised it where the message opens with it, and for a step whose result the message names.
    /// </summary>
    internal static string Show(string message, string node, IReadOnlyDictionary<string, string> names)
    {
        // Where each id stands in the stored message; replaced from the end, so a name is never read as part of it.
        var found = new SortedDictionary<int, string>();
        var own = $"'{node}'";
        if (message.IndexOf(own, StringComparison.Ordinal) is var subject and >= 0 && names.ContainsKey(node) &&
            message.AsSpan(0, subject).IndexOfAnyExcept(Lead) < 0)
            found[subject + 1] = node;
        for (var at = message.IndexOf(Producer, StringComparison.Ordinal); at >= 0; at = message.IndexOf(Producer, at + Producer.Length, StringComparison.Ordinal))
        {
            var start = at + Producer.Length;
            var end = message.IndexOf('\'', start);
            if (end > start && names.ContainsKey(message[start..end]))
                found[start] = message[start..end];
        }
        foreach (var (start, id) in found.Reverse())
            message = $"{message[..start]}{names[id]}' ({id}){message[(start + id.Length + 1)..]}";
        return message;
    }

    // What may stand before the step that raised the incident: the words that say what it is ("Node ", "Set Output ").
    private static readonly System.Buffers.SearchValues<char> Lead =
        System.Buffers.SearchValues.Create(" ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");
}
