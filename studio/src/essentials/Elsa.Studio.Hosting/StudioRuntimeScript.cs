using System.Text.Json;
using Elsa.Studio.Core.Models;

namespace Elsa.Studio.Hosting;

/// <summary>
/// Builds the <c>/studio-runtime.js</c> body that seeds <c>window.__ELSA_STUDIO_RUNTIME__</c> in the browser.
///
/// <para>This is browser-visible configuration, so it must never contain a server-side secret. In particular the
/// backend host management key (<c>Studio:BackendModuleManagementApiKey</c>) is intentionally absent (ADR 0037): it is
/// a server-side-only credential the Studio management bridge attaches on Studio→backend calls, and browser clients
/// must never carry a host management key. The extracted, testable shape lets a regression test assert the key is not
/// present even when it is configured.</para>
/// </summary>
internal static class StudioRuntimeScript
{
    public const string GlobalName = "window.__ELSA_STUDIO_RUNTIME__";

    /// <summary>Builds the browser runtime config object surfaced to the SPA. Contains no server-side secrets.</summary>
    public static Dictionary<string, object?> BuildRuntimeConfig(IConfiguration configuration, bool authEnabled, StudioBackendAuthority? authority = null) =>
        new()
        {
            // This is the browser-facing URL. Server-side calls use Studio:BackendServerBaseUrl when supplied, with
            // Studio:BackendBaseUrl as the backwards-compatible single-host fallback.
            ["backendBaseUrl"] = (authority is null ? configuration["Studio:BackendBaseUrl"] : authority.BrowserBaseUrl) ?? "",
            ["backendId"] = configuration["Studio:BackendId"] ?? "legacy",
            ["hostId"] = configuration["Studio:HostId"] ?? "default",
            // Surface the user-auth seam so the shell can attach real bearer tokens (and 401-refresh-retry) against the
            // backend identity endpoints. Omitted endpoints fall back to the SDK defaults (`/_elsa/identity/token`);
            // when Enabled is false the shell keeps booting anonymously.
            ["auth"] = BuildAuthRuntimeConfig(configuration, authEnabled),
            ["workflows"] = BuildWorkflowsRuntimeConfig(configuration),
            ["activityDefinitions"] = BuildActivityDefinitionsRuntimeConfig(configuration),
            ["attention"] = new Dictionary<string, object?>
            {
                ["hostApiEnabled"] = configuration.GetValue("Studio:Attention:HostApiEnabled", defaultValue: false)
            },
            ["dashboard"] = BuildDashboardRuntimeConfig(configuration),
            ["branding"] = PublicPresentation(configuration, "Studio:Branding", ["ProductName", "Subtitle", "AccentColor", "LogoUrl", "FaviconUrl", "HelpUrl", "PrivacyUrl"]),
            ["appearance"] = BuildAppearanceRuntimeConfig(configuration)
        };

    /// <summary>Renders the full <c>/studio-runtime.js</c> body.</summary>
    public static string Render(IConfiguration configuration, bool authEnabled) =>
        $"{GlobalName} = {JsonSerializer.Serialize(BuildRuntimeConfig(configuration, authEnabled))};";

    private static Dictionary<string, object?> PublicPresentation(IConfiguration configuration, string section, string[] keys) =>
        keys.Where(key => configuration[$"{section}:{key}"] is not null)
            .ToDictionary(key => char.ToLowerInvariant(key[0]) + key[1..], key => (object?)configuration[$"{section}:{key}"]);

    private static Dictionary<string, object?> BuildAppearanceRuntimeConfig(IConfiguration configuration)
    {
        const string section = "Studio:Appearance";
        var appearance = PublicPresentation(configuration, section, ["Mode", "Theme"]);
        appearance["includeBuiltInThemes"] = configuration.GetValue($"{section}:IncludeBuiltInThemes", defaultValue: true);
        appearance["themes"] = configuration.GetSection($"{section}:Themes").GetChildren().Select(theme =>
        {
            var definition = PublicPresentation(configuration, theme.Path, ["Name", "Description", "BaseTheme", "AccentColor", "LogoUrl", "StylesheetUrl"]);
            definition["id"] = theme.Key;
            definition.TryAdd("name", theme.Key);
            return definition;
        }).ToArray();
        return appearance;
    }

    private static Dictionary<string, object?> BuildAuthRuntimeConfig(IConfiguration configuration, bool authEnabled)
    {
        var auth = new Dictionary<string, object?>
        {
            ["enabled"] = authEnabled
        };

        var tokenEndpoint = configuration["Studio:Auth:TokenEndpoint"];
        if (!string.IsNullOrWhiteSpace(tokenEndpoint))
            auth["tokenEndpoint"] = tokenEndpoint;

        var refreshEndpoint = configuration["Studio:Auth:RefreshEndpoint"];
        if (!string.IsNullOrWhiteSpace(refreshEndpoint))
            auth["refreshEndpoint"] = refreshEndpoint;

        return auth;
    }

    private static Dictionary<string, object?> BuildWorkflowsRuntimeConfig(IConfiguration configuration) =>
        new()
        {
            ["autosaveEnabledByDefault"] = configuration.GetValue("Studio:Workflows:AutosaveEnabledByDefault", defaultValue: true)
        };

    private static Dictionary<string, object?> BuildActivityDefinitionsRuntimeConfig(IConfiguration configuration) =>
        new()
        {
            ["localRecovery"] = new Dictionary<string, object?>
            {
                // Provider manifests may contain sensitive authoring state, so device-local recovery is an explicit
                // host policy opt-in rather than a browser default.
                ["enabled"] = configuration.GetValue("Studio:ActivityDefinitions:LocalRecovery:Enabled", defaultValue: false),
                ["ttlMinutes"] = configuration.GetValue("Studio:ActivityDefinitions:LocalRecovery:TtlMinutes", defaultValue: 1440)
            }
        };

    private static Dictionary<string, object?> BuildDashboardRuntimeConfig(IConfiguration configuration) =>
        new()
        {
            ["defaultRefreshIntervalMs"] = (long)TimeSpan.FromMinutes(
                configuration.GetValue("Studio:Dashboard:DefaultRefreshIntervalMinutes", 5)).TotalMilliseconds,
            ["widgetTimeoutMs"] = (long)TimeSpan.FromSeconds(
                configuration.GetValue("Studio:Dashboard:WidgetTimeoutSeconds", 10)).TotalMilliseconds,
            ["pinnedWidgetIds"] = configuration.GetSection("Studio:Dashboard:PinnedWidgetIds").Get<string[]>() ?? []
        };
}
