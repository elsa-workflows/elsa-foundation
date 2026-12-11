using System.Text.RegularExpressions;

namespace Elsa3.Migration.Tooling.Report;

/// <summary>
/// Reads an Elsa 4 compilation refusal for the report (#6315): the refusal is an exception message with no diagnostics,
/// and usually no code, so the message is what says why. The report carries it as it is (spec 1237 FR-019, Q14); a
/// leading code (<c>VF-ACT-014: …</c>) becomes the finding's code, and the first <c>node '&lt;id&gt;'</c> its node id.
/// </summary>
internal static partial class CompileRefusalText
{
    /// <summary>Splits the message into its leading code, its first node id and the rest of its text.</summary>
    public static (string? Code, string? NodeId, string Text) Read(string? message)
    {
        var text = (message ?? string.Empty).Trim();
        string? code = null;
        if (LeadingCode().Match(text) is { Success: true } match)
        {
            code = match.Groups["code"].Value;
            text = text[match.Length..];
        }

        var nodeId = NodeId().Match(text) is { Success: true } nodeMatch ? nodeMatch.Groups["id"].Value : null;
        return (code, nodeId, text);
    }

    [GeneratedRegex(@"^(?<code>[A-Z][A-Z0-9]*(?:-[A-Z0-9]+)+):\s*", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingCode();

    [GeneratedRegex(@"\bnode '(?<id>[^']+)'", RegexOptions.CultureInvariant)]
    private static partial Regex NodeId();
}
