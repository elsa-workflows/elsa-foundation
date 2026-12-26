namespace Elsa.Architecture.Tests;

/// <summary>
/// The one way these guards decide which Elsa domain a path belongs to, so the InternalsVisibleTo rule, the
/// feature-class rule and any per-domain activation agree on what "the same domain" means.
/// </summary>
/// <remarks>
/// <para>
/// A domain is named after its folder: a module or a part of <c>modules/Workflows</c>. Folders with
/// the same name are one domain, so production code and its tests map to the same key. The engine is one domain, together
/// with its endpoints and web hosting in <c>modules/Workflows/src/Runtime</c>. Its activity contracts belong to the activities.
/// </para>
/// <para>
/// The command line and the Elsa 3 migration command share internals with their tests, so they have a domain. The other
/// hosts, tools, samples and Studio have none.
/// </para>
/// </remarks>
internal static class ElsaDomains
{
    /// <summary>
    /// The domain key of a repository-relative path (either separator), or <see langword="null"/> when the path
    /// belongs to no domain.
    /// </summary>
    internal static string? Of(string relativePath)
    {
        var segments = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);

        return segments switch
        {
            ["engine", "src" or "tests", "Activities", _, ..] => "Activities",
            ["engine", "src" or "tests", _, _, ..] => "Runtime",
            ["modules", "Workflows", "src" or "tests", var area, _, ..] => area,
            ["foundation" or "modules", var name, "src" or "tests", _, ..] => name,
            ["hosts", "src" or "tests", "Cli", _, ..] => "Cli",
            ["hosts", "src", "Elsa3.Migration.Cli", _, ..] => "Elsa3",
            _ => null
        };
    }
}
