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
        "In Elsa 3 that was the live HTTP response object, which only lived within one burst of execution; Elsa 4 has no such output and the conversion drops the capture";

    private const string Outputs =
        "capture StatusCode, ParsedContent or ResponseHeaders into variables of their own and use those instead of the response object " +
        "(for a text that describes the response, build it from the status code and the content)";

    /// <summary>A use of <paramref name="subject"/> ("variable 'X'" or "memory slot 'id'") by a binding or an expression.</summary>
    internal static Elsa3ExpressionRewriteIssue Use(string subject, string node) => new(
        Elsa3ActivityDiagnosticCodes.OutputNotRepresentable,
        $"This uses {subject}, which Send HTTP Request '{node}' captured its Result into. {Held}, so the value used here would differ.",
        $"In the Elsa 3 workflow, {Outputs}, or remove the Result capture from '{node}' if nothing needs the response object, before import.");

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
