namespace Elsa.Workflows.Runtime.KernelApi;

/// <summary>
/// Shows a step by the name its author gave it, beside its id, in the message of an incident or warning a reader is
/// served (#6959). The kernel names a step by its node id, and the stored message keeps that: the names are frozen per
/// source reference and are no part of the executable, so they are added where the message is read.
/// </summary>
internal static class IncidentStepNames
{
    // The words the kernel puts before a step's quoted id. Anything else in quotes (an input, a field, a variable, an
    // outcome) is no step, also where it shares a step's id.
    private static readonly string[] Opening = ["Node '", "Finish node '", "Complete node '", "Set Output '", "Script '"];
    private static readonly string[] Anywhere = ["GraphActivity '", "graph activity '", "the result of '", "another step ('"];
    private const string Sets = "' sets ";
    private const string UnquotedComplete = "Complete node ";
    private const string Computed = " computed ";

    /// <summary>
    /// <paramref name="message"/> with each step it names shown as <c>'Name' (id)</c>, as a refusal at publication names
    /// a step. The step may be the one that raised the message or another: a container repeats its child's fault. A
    /// step without a name in <paramref name="names"/> reads as stored. <paramref name="steps"/> are the ids of every
    /// step, named or not: an id is read whole among them before its name is looked up, so a named id is not read inside
    /// a longer one that has no name.
    /// </summary>
    internal static string Show(string message, IReadOnlyDictionary<string, string> names, IEnumerable<string>? steps = null)
    {
        // Every id, the longest first.
        var ids = names.Keys.Concat(steps ?? []).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal)
            .OrderByDescending(id => id.Length).ToArray();
        // Where each id stands in the stored message; replaced from the end, so a name is never read as part of it.
        var found = new SortedDictionary<int, string>();
        foreach (var words in Opening)
            if (message.StartsWith(words, StringComparison.Ordinal))
                Find(words.Length);
        foreach (var words in Anywhere)
            for (var at = message.IndexOf(words, StringComparison.Ordinal); at >= 0; at = message.IndexOf(words, at + words.Length, StringComparison.Ordinal))
                Find(at + words.Length);
        // "'id' sets <label> …" opens with the step itself.
        if (message.StartsWith('\'') && Named(message, 1, ids, names) is { } setter && message.AsSpan(1 + setter.Length).StartsWith(Sets, StringComparison.Ordinal))
            found[1] = setter;
        foreach (var (start, id) in found.Reverse())
            message = $"{message[..start]}{names[id]}' ({id}){message[(start + id.Length + 1)..]}";
        // "Complete node id computed …" names the step without quotes.
        if (message.StartsWith(UnquotedComplete, StringComparison.Ordinal))
            foreach (var id in ids)
                if (message.AsSpan(UnquotedComplete.Length).StartsWith(id + Computed, StringComparison.Ordinal))
                    return names.TryGetValue(id, out var name)
                        ? $"{UnquotedComplete}'{name}' ({id}){message[(UnquotedComplete.Length + id.Length)..]}"
                        : message;
        return message;

        void Find(int start)
        {
            if (Named(message, start, ids, names) is { } id) found[start] = id;
        }
    }

    // The step whose id, closed by its quote, stands at this place, if it has a name. The longest id is read, among
    // every step's (ids is longest first), so an id that holds a quote is not read as a shorter one.
    private static string? Named(string message, int start, string[] ids, IReadOnlyDictionary<string, string> names)
    {
        var rest = message.AsSpan(start);
        foreach (var id in ids)
            if (rest.Length > id.Length && rest[id.Length] == '\'' && rest.StartsWith(id, StringComparison.Ordinal))
                return names.ContainsKey(id) ? id : null;
        return null;
    }
}
