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
    /// a longer one that has no name, nor is anything inside an id that was read.
    /// </summary>
    internal static string Show(string message, IReadOnlyDictionary<string, string> names, IEnumerable<string>? steps = null)
    {
        // Every id, the longest first.
        var ids = names.Keys.Concat(steps ?? []).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal)
            .OrderByDescending(id => id.Length).ToArray();
        // Each id the message holds where the kernel names a step, read whole, named or not; by where it stands.
        var read = new SortedDictionary<int, (string Id, bool Quoted)>();
        foreach (var words in Opening)
            if (message.StartsWith(words, StringComparison.Ordinal))
                Read(words.Length);
        foreach (var words in Anywhere)
            for (var at = message.IndexOf(words, StringComparison.Ordinal); at >= 0; at = message.IndexOf(words, at + words.Length, StringComparison.Ordinal))
                Read(at + words.Length);
        // "'id' sets <label> …" opens with the step itself.
        if (message.StartsWith('\'') && Whole(message, 1, ids) is { } setter && message.AsSpan(1 + setter.Length).StartsWith(Sets, StringComparison.Ordinal))
            read[1] = (setter, true);
        // "Complete node id computed …" names the step without quotes.
        if (message.StartsWith(UnquotedComplete, StringComparison.Ordinal) &&
            ids.FirstOrDefault(id => message.AsSpan(UnquotedComplete.Length).StartsWith(id + Computed, StringComparison.Ordinal)) is { } unquoted)
            read[UnquotedComplete.Length] = (unquoted, false);

        // An id read whole is one step: the words of a step reference inside it, its closing quote too, are part of it.
        var shown = new List<(int Start, string Id, bool Quoted)>();
        var end = 0;
        foreach (var (at, (id, quoted)) in read)
        {
            if (at <= end) continue;
            end = at + id.Length + (quoted ? 1 : 0);
            if (names.ContainsKey(id)) shown.Add((at, id, quoted));
        }
        // Replaced from the end, so a name is never read as part of the message.
        for (var i = shown.Count - 1; i >= 0; i--)
        {
            var (at, id, quoted) = shown[i];
            message = quoted
                ? $"{message[..at]}{names[id]}' ({id}){message[(at + id.Length + 1)..]}"
                : $"{message[..at]}'{names[id]}' ({id}){message[(at + id.Length)..]}";
        }
        return message;

        void Read(int at)
        {
            if (Whole(message, at, ids) is { } id) read[at] = (id, true);
        }
    }

    // The step whose id, closed by its quote, stands at this place, named or not. The longest id is read (ids is longest
    // first), so an id that holds a quote is not read as a shorter one.
    private static string? Whole(string message, int at, string[] ids)
    {
        var rest = message.AsSpan(at);
        foreach (var id in ids)
            if (rest.Length > id.Length && rest[id.Length] == '\'' && rest.StartsWith(id, StringComparison.Ordinal))
                return id;
        return null;
    }
}
