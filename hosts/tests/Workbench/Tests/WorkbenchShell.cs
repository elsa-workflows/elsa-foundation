using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Elsa.Workbench.Tests;

/// <summary>
/// A stock Workbench composition as an operator deploys it: the hosting environment, the committed shell file
/// (copied in as <c>shells.json</c>), an optional environment overlay (copied in as <c>shells.{Environment}.json</c>),
/// and the settings the operator must supply on top because the committed files deliberately leave them blank.
/// </summary>
public sealed record WorkbenchShell(
    string Environment,
    string ShellFile,
    string? EnvironmentOverlay,
    IReadOnlyDictionary<string, string> Settings)
{
    private const string FeaturesPath = "CShells:Shells:default:Features";

    public static readonly WorkbenchShell Development = new("Development", "shells.json", null, new Dictionary<string, string>());

    // Configuration attestation exercises live shell replacement without an owned workflow engine, so also without the
    // features that publish workflows: a shell that publishes needs the engine to activate what it publishes.
    public static readonly WorkbenchShell Reloadable = Development with
    {
        Settings = new Dictionary<string, string>
        {
            ["DOTNET_USE_POLLING_FILE_WATCHER"] = "true",
            [$"{FeaturesPath}:DecisionsWorkflows"] = "false",
            [$"{FeaturesPath}:HttpConnections"] = "false",
            [$"{FeaturesPath}:ActivitiesHttp"] = "false",
            [$"{FeaturesPath}:WorkflowDashboardQueries"] = "false",
            [$"{FeaturesPath}:UserTasksRuntime"] = "false",
            [$"{FeaturesPath}:WorkflowsRuntimeHosting"] = "false",
            [$"{FeaturesPath}:WorkflowsRuntimeApi"] = "false",
            [$"{FeaturesPath}:WorkflowsRuntimeUserTasksApi"] = "false",
            [$"{FeaturesPath}:WorkflowsPublishing"] = "false",
            [$"{FeaturesPath}:WorkflowsPublishingApi"] = "false",
            [$"{FeaturesPath}:WorkflowsPublishingEntityFrameworkCore"] = "false",
            [$"{FeaturesPath}:ActivitiesDispatchWorkflowDesign"] = "false",
            [$"{FeaturesPath}:ActivitiesGraphDesign"] = "false",
            [$"{FeaturesPath}:AgentDesign"] = "false",
            [$"{FeaturesPath}:AgentApi"] = "false",
            [$"{FeaturesPath}:Elsa3ImportActivitiesPublishing"] = "false"
        }
    };

    public static readonly WorkbenchShell Baseline = new("Development", "shells.baseline.json", null, new Dictionary<string, string>());

    /// <summary>
    /// <c>shells.Production.json</c> blanks the demo secrets committed in <c>shells.json</c> and turns off OpenIddict's
    /// ephemeral development keys, so a Production host must be given its own durable-recovery HMAC key, initial admin
    /// password, and OpenIddict token signing key. Activation fails without any one of them.
    /// </summary>
    public static readonly WorkbenchShell Production = new("Production", "shells.json", "shells.Production.json", new Dictionary<string, string>
    {
        // appsettings.Production.json validates instead of migrating, because a deployment applies migrations before
        // the host runs. This test starts against an empty database with no such step, which is the case that policy
        // is built to refuse, so it migrates on activation like the other compositions. One override covers every
        // module: Secrets reads this same key since its own MigratePolicy setting was retired.
        ["Elsa:Persistence:EntityFramework:Migrate:Policy"] = "AutoMigrate",
        [$"{FeaturesPath}:WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence:RecoveryContinuationSigningKey"] = "smoke-test-recovery-continuation-signing-key",
        [$"{FeaturesPath}:FoundationIdentityAspNetCoreIdentityEntityFrameworkCore:SeedAdminPassword"] = $"Smoke-{Guid.NewGuid():n}!",
        [$"{FeaturesPath}:FoundationIdentityOpenIddict:SigningKey"] = Convert.ToBase64String(RSA.Create(2048).ExportPkcs8PrivateKey())
    });

    public static readonly IReadOnlyDictionary<string, WorkbenchShell> All = new[] { Development, Baseline, Production }
        .ToDictionary(shell => shell.Name, StringComparer.Ordinal);

    public string Name => EnvironmentOverlay is null ? ShellFile : $"{ShellFile} + {EnvironmentOverlay}";

    /// <summary>This composition with one operator-supplied default-shell feature setting left out.</summary>
    public WorkbenchShell Without(string featureSetting)
    {
        var key = $"{FeaturesPath}:{featureSetting}";
        return Settings.ContainsKey(key)
            ? this with { Settings = Settings.Where(setting => setting.Key != key).ToDictionary() }
            : throw new ArgumentException($"{Name} does not supply {featureSetting}.", nameof(featureSetting));
    }

    /// <summary>The feature names the committed shell file and overlay list for the default shell.</summary>
    public IReadOnlySet<string> ListedFeatures() =>
        new[] { ShellFile, EnvironmentOverlay }
            .OfType<string>()
            .SelectMany(file => FeatureSection(file).Select(feature => feature.Key))
            .ToHashSet(StringComparer.Ordinal);

    private static JsonObject FeatureSection(string file)
    {
        var node = JsonNode.Parse(File.ReadAllText(WorkbenchBuild.SourceFile(file)));
        foreach (var segment in FeaturesPath.Split(':'))
            node = node?[segment];

        return node?.AsObject() ?? throw new InvalidOperationException($"{file} has no {FeaturesPath} section.");
    }
}
