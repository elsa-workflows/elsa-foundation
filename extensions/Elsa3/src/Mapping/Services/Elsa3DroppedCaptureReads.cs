using Elsa3.Models;

namespace Elsa3.Mapping.Services;

/// <summary>
/// The refusals of a use of a memory slot an Elsa 3 Send HTTP Request captured its <c>Result</c> into (#6418). Elsa 3's
/// value was the live <c>HttpResponseMessage</c>, which was never persisted; Elsa 4 has no such output. A capture nothing
/// uses is dropped without a change in behaviour, so only a use is refused, where it is used.
/// </summary>
internal static class Elsa3DroppedCaptureReads
{
    private const string Held =
        "In Elsa 3 that was the live HTTP response object, which Elsa 3 never saved with the workflow, so it was gone once the workflow paused or finished; Elsa 4 has no such output and the conversion drops the capture";

    private const string Outputs =
        "capture StatusCode, ParsedContent or ResponseHeaders into variables of their own and use those instead of the response object " +
        "(for a text that describes the response, build it from the status code and the content, for example '\"Status \" + getAcmeStatus() + \": \" + JSON.stringify(getAcmeBody())'; " +
        "the text Elsa 3 made from the response object was .NET's description of it, with the status code, the reason phrase, the HTTP version and the headers, and without the body)";

    /// <summary>A use of <paramref name="subject"/> ("variable 'X'" or "memory slot 'id'") by a binding or an expression.</summary>
    /// <param name="otherWriters">
    /// How many other activities write the same slot (a capture or a Set Variable). With any, the conversion cannot tell
    /// whether this use sees the response object or one of their values, and the finding says so instead of claiming it.
    /// </param>
    internal static Elsa3ExpressionRewriteIssue Use(string subject, string node, int otherWriters = 0) => otherWriters == 0
        ? new(
            Elsa3ActivityDiagnosticCodes.OutputNotRepresentable,
            $"This uses {subject}, which Send HTTP Request '{node}' captured its Result into. {Held}, so the value used here would differ.",
            $"In the Elsa 3 workflow, {Outputs}, or remove the Result capture from '{node}' if nothing needs the response object, and run the migration again. " +
            Replacement(node, subject))
        : new(
            Elsa3ActivityDiagnosticCodes.OutputNotRepresentable,
            $"This uses {subject}. Send HTTP Request '{node}' captures its Result into it, and {(otherWriters == 1 ? "1 other activity also writes" : $"{otherWriters} other activities also write")} it. " +
            $"The conversion cannot decide which of those writes this use sees: it does not follow the order the workflow runs in. {Held}, so a use that sees the response object would get another value, " +
            "and every use of it is reported until the capture has a variable of its own.",
            $"In Elsa 3, give the Result capture of '{node}' a variable of its own and run the migration again: add a variable (for example 'AcmeResponse', type Object) and select it as the Result output of '{node}' in place of this one. " +
            $"When nothing needs the response object, clear the Result output of '{node}' instead. " +
            "Before: 'AcmeSendOrder' captures Result into 'AcmeState', which a Set Variable also writes, and 'return getAcmeState();' is reported. " +
            "After: 'AcmeSendOrder' captures Result into 'AcmeResponse'; 'return getAcmeState();' reads only what the Set Variable wrote and converts. " +
            $"Check every use that runs after '{node}' and before the next write of the variable: in Elsa 3 it saw the response object. Point each of those at the new variable; " +
            $"the next run then reports only those, with what to use instead ({Outputs}). The other uses need no change. " +
            "To save that run, replace those uses in the same edit. " + Replacement(node, "the new variable"));

    /// <summary>
    /// What a use of the response object becomes, with what to check: the same text for a capture with a variable of its
    /// own and for one that still shares its variable, so the second does not cost a run to learn it.
    /// </summary>
    private static string Replacement(string node, string subject) =>
        "Before: 'AcmeSendOrder' captures Result into 'AcmeResponse', and a script reads 'getAcmeResponse().StatusCode'. " +
        "After: 'AcmeSendOrder' has no Result output and captures StatusCode into variable 'AcmeStatus' of type Object " +
        "(in the activity's JSON: \"statusCode\": { \"typeName\": \"Int32\", \"memoryReference\": { \"id\": \"<the id of variable AcmeStatus>\" } }), and the script reads 'getAcmeStatus()'. " +
        "Check when the new variables are filled: Elsa 3 set StatusCode, ParsedContent and ResponseHeaders whenever a response arrived, also one whose status matched none of the expected status codes; " +
        "on a time-out or a failure to connect it set none of them, as it set no Result, so read them only where a response arrived (not on what the 'Timeout' or 'Failed to connect' port leads to). " +
        $"Check also a use that can run before '{node}' as well as after it (in a loop, or where paths join): before the request, {subject} held what it had before, null when nothing else wrote it, " +
        "and the new variables do the same, so a test like 'getAcmeResponse() != null' becomes 'getAcmeStatus() != null'. " +
        $"The end state: '{node}' has no Result output (its 'result' property is gone from the activity's JSON), and no script or input reads a variable that held the response object.";

    /// <summary>A script construct that can reach a variable without naming it where the conversion can see it.</summary>
    internal static Elsa3ExpressionRewriteIssue IndirectRead(string construct, IReadOnlyList<string> variables) => new(
        Elsa3ActivityDiagnosticCodes.OutputNotRepresentable,
        $"JavaScript uses '{construct}', which can reach a variable without naming it, and {string.Join(", ", variables.Select(name => $"'{name}'"))} is captured from a Send HTTP Request's Result. " +
        $"{Held}, so a read that reaches it would see another value.",
        $"In the Elsa 3 workflow, remove the Result capture if nothing needs the response object, or {Outputs}; or rewrite the script without '{construct}', before import.");

    internal static Elsa3ExpressionRewriteIssue ComputedRead(IReadOnlyList<string> variables) => new(
        Elsa3ActivityDiagnosticCodes.OutputNotRepresentable,
        $"JavaScript reads variables by a computed name, and {string.Join(", ", variables.Select(name => $"'{name}'"))} is captured from a Send HTTP Request's Result. " +
        $"{Held}, so a computed read that reaches it would see another value.",
        $"In the Elsa 3 workflow, read variables by their literal names here, or {Outputs} and remove the Result capture, before import.");
}
