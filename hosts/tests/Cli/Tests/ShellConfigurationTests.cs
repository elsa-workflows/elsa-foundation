using System.Reflection;
using System.Text.Json;
using Elsa.Cli.Worker;
using Elsa.Persistence.EntityFrameworkCore;
using Xunit;

namespace Elsa.Cli.Tests;

/// <summary>
/// How the tool reads a host's shell configuration. Every case here is one where
/// reading the file wrongly would look like success: a shape the reader does not understand presents as
/// "this shell enables nothing", and a check that compared nothing would still report itself as run.
/// </summary>
public sealed class ShellConfigurationTests : IDisposable
{
    private readonly TempDirectory host = new("elsa-cli-shells-");

    public ShellConfigurationTests()
    {
        // The two files HostLayout requires. Nothing here reaches the worker: shell configuration is read
        // by the front end, before a worker is ever launched.
        File.WriteAllText(host.File("Contoso.Host.runtimeconfig.json"), "{}");
        File.WriteAllText(host.File("Contoso.Host.deps.json"), "{}");
    }

    public void Dispose() => host.Dispose();

    [Fact]
    public void A_features_section_mixing_array_and_object_map_children_is_refused()
    {
        var run = List("""{"CShells":{"Shells":{"default":{"Features":{"0":"WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence","WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence":{}}}}}}""");

        Assert.Equal(ToolExitCode.ResolutionFailure, run.ExitCode);
        Assert.Contains("shells-configuration-invalid", run.Text, StringComparison.Ordinal);
        Assert.Contains("mixes array and object-map children", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_feature_whose_value_is_neither_a_boolean_nor_an_object_is_refused()
    {
        var run = List("""{"CShells":{"Shells":{"default":{"Features":{"WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence":"PostgreSql"}}}}}""");

        Assert.Equal(ToolExitCode.ResolutionFailure, run.ExitCode);
        Assert.Contains("must be true, false, a 'true'/'false' string, or an object", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_array_entry_with_no_name_is_refused()
    {
        var run = List("""{"CShells":{"Shells":{"default":{"Features":[{"Provider":"PostgreSql"}]}}}}""");

        Assert.Equal(ToolExitCode.ResolutionFailure, run.ExitCode);
        Assert.Contains("must define a non-empty 'Name' property", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_malformed_shells_file_is_refused_without_quoting_its_contents()
    {
        var run = List("""{"CShells": {"Shells": """);

        Assert.Equal(ToolExitCode.ResolutionFailure, run.ExitCode);
        Assert.Contains("shells-configuration-unreadable", run.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("CShells", run.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_key_of_the_hosts_provider_is_the_one_the_host_reads()
    {
        // Elsa.Cli keeps its internals to itself, so the constant is read by reflection.
        var key = typeof(ShellConfiguration).GetField("HostProviderKey", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue();

        Assert.Equal(EfHostProvider.ConfigurationKey, key);
    }

    /// <summary>A shell's own configuration wins over the shells files, and those over the host's appsettings.</summary>
    [Theory]
    [InlineData("MySql", "PostgreSql", "SqlServer", "MySql")]
    [InlineData(null, "PostgreSql", "SqlServer", "PostgreSql")]
    [InlineData(null, " ", "SqlServer", null)]
    [InlineData(null, null, null, null)]
    public void Each_feature_carries_the_provider_its_host_names(string? shell, string? shells, string? appSettings, string? expected)
    {
        File.WriteAllText(host.File("appsettings.json"), $"{{{HostProvider(appSettings)}}}");
        File.WriteAllText(host.File("shells.json"),
            $$"""{ {{HostProvider(shells)}}, "CShells": { "Shells": { "default": { "Configuration": { {{HostProvider(shell)}} }, "Features": { "Module": {} } } } } }""");

        var feature = Assert.Single(ShellConfiguration.Read(host.Path, "Production")!.EnabledFeatures("default"));

        Assert.Null(feature.Provider);
        Assert.Equal(expected, feature.HostProvider);

        static string HostProvider(string? provider) =>
            $$""" "Elsa": { "Persistence": { "EntityFramework": { "Provider": {{JsonSerializer.Serialize(provider)}} } } }""";
    }

    /// <summary>A baked image keeps the base host's demo shells beside the host, and starts from the profile's shells instead.</summary>
    [Fact]
    public void A_baked_profiles_shells_replace_the_ones_beside_the_host_and_the_overlay_and_mounted_settings_still_apply()
    {
        Directory.CreateDirectory(host.File("profile"));
        File.WriteAllText(host.File("profile/profile-desired.json"), "{}");
        File.WriteAllText(host.File("profile/shells.json"), Shells("Baked"));
        File.WriteAllText(host.File("shells.json"), Shells("Demo"));
        File.WriteAllText(host.File("shells.Production.json"), Shells("Overlay"));
        Directory.CreateDirectory(host.File("settings"));
        File.WriteAllText(host.File("settings/shells.json"), Shells("Mounted"));

        var features = ShellConfiguration.Read(host.Path, "Production")!.EnabledFeatures("default");

        Assert.Equal(["Baked", "Mounted", "Overlay"], features.Select(feature => feature.Feature));

        static string Shells(string feature) => $$"""{ "CShells": { "Shells": { "default": { "Features": { "{{feature}}": {} } } } } }""";
    }

    private CliRun List(string shells)
    {
        File.WriteAllText(host.File("shells.json"), shells);
        return DotnetElsa.Run("persistence", "list", "--host", host.Path, "--from-host", "--shell", "default");
    }
}
