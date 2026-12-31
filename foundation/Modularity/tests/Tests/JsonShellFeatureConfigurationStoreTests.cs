using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CShells;
using CShells.AspNetCore.Configuration;
using CShells.Configuration;
using CShells.DependencyInjection;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Modularity.Api.Extensions;
using Elsa.Modularity.Api.Options;
using Elsa.Modularity.Api.Reloading;
using Elsa.Modularity.Api.Services;
using Elsa.Modularity.Core.Contracts;
using Elsa.Modularity.Core.Exceptions;
using Elsa.Modularity.Core.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Modularity.Tests;

public sealed class JsonShellFeatureConfigurationStoreTests : IAsyncDisposable
{
    private const string SharedRevisionKey = "revision-key-shared-by-every-instance";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"elsa-modularity-{Guid.NewGuid():N}");
    private readonly string _shellsPath;
    private readonly List<IConfigurationRoot> _configurations = [];

    public JsonShellFeatureConfigurationStoreTests()
    {
        Directory.CreateDirectory(_directory);
        _shellsPath = Path.Combine(_directory, "shells.json");
        File.WriteAllText(_shellsPath, """
        {
          "CShells": {
            "Shells": {
              "default": {
                "Features": {
                  "Existing": {
                    "Enabled": true
                  },
                  "Disabled": false
                }
              },
              "tenant-a": {
                "Features": {
                  "TenantFeature": {
                    "Value": "tenant"
                  }
                },
                "Configuration": {
                  "Foo": {
                    "Bar": "baz"
                  }
                }
              }
            }
          }
        }
        """);
    }

    [Fact]
    public async Task LoadReturnsEnabledFeaturesAndRevision()
    {
        var snapshot = await CreateStore().LoadAsync();

        Assert.NotEmpty(snapshot.Revision);
        Assert.True(snapshot.Features.ContainsKey("Existing"));
        Assert.False(snapshot.Features.ContainsKey("Disabled"));
        Assert.True(snapshot.Features["Existing"].GetProperty("Enabled").GetBoolean());
    }

    [Fact]
    public async Task Saved_and_reloaded_feature_configuration_retains_its_raw_json()
    {
        const string raw = """{ "Key":"\u0041", "n":1.0, "nil":null, "large":9007199254740993 }""";
        var store = CreateStore();
        var current = await store.LoadAsync();
        using var data = JsonDocument.Parse(raw);
        var saved = await store.SaveAsync(current.Revision, [new("Raw", true, data.RootElement)]);
        Assert.Equal(raw, saved.Features["Raw"].GetRawText());
        Assert.Equal(raw, (await CreateStore().LoadAsync()).Features["Raw"].GetRawText());
    }

    [Fact]
    public async Task Complete_file_depth_is_checked_before_feature_configuration_is_saved()
    {
        var store = CreateStore();
        var current = await store.LoadAsync();
        var before = await File.ReadAllBytesAsync(_shellsPath);
        var raw = string.Concat(Enumerable.Repeat("{\"next\":", 60)) + "0" + new string('}', 60);
        using var data = JsonDocument.Parse(raw);
        await Assert.ThrowsAnyAsync<JsonException>(() => store.SaveAsync(current.Revision, [new("Deep", true, data.RootElement)]));
        Assert.Equal(before, await File.ReadAllBytesAsync(_shellsPath));
    }

    [Fact]
    public async Task SaveReplacesFeatureMapWithEnabledFeatures()
    {
        var store = CreateStore();
        var snapshot = await store.LoadAsync();

        await store.SaveAsync(snapshot.Revision,
        [
            new FeatureConfigurationChange("Existing", false, Json("{}")),
            new FeatureConfigurationChange("NewFeature", true, Json("""{"value":"abc"}"""))
        ]);

        var updated = await store.LoadAsync();
        Assert.False(updated.Features.ContainsKey("Existing"));
        Assert.Equal("abc", updated.Features["NewFeature"].GetProperty("value").GetString());
    }

    [Fact]
    public async Task SaveRefreshesTheHostConfigurationBeforeTheActualShellReload()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = _directory });
        builder.Configuration.Sources.Clear();
        // Hold the watcher completely: an immediate successful apply must not depend on its timing.
        builder.Configuration.AddJsonFile(_shellsPath, optional: false, reloadOnChange: false);
        builder.Services.AddSingleton<IWebHostEnvironment>(new FakeEnvironment(_directory));
        builder.Services.AddModularityApi();
        builder.Services.AddCShells(shells => shells
            .WithAssemblies(typeof(SavedConfigurationProbeFeature).Assembly)
            .WithConfigurationProvider(builder.Configuration));
        using var host = builder.Build();
        var registry = host.Services.GetRequiredService<IShellRegistry>();
        var first = await registry.GetOrActivateAsync("default");
        Assert.Null(first.ServiceProvider.GetService<SavedConfigurationProbe>());
        await using (var scope = first.BeginScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<HostBuilderContext>();
            Assert.Same(host.Services.GetRequiredService<HostBuilderContext>(), context);
            Assert.Same(builder.Configuration, context.Configuration);
            Assert.IsType<ShellConfiguration>(scope.ServiceProvider.GetRequiredService<IConfiguration>());
            var store = scope.ServiceProvider.GetRequiredService<IShellFeatureConfigurationStore>();
            var before = await store.LoadAsync();

            await store.SaveAsync(before.Revision,
                [new FeatureConfigurationChange("SavedConfigurationProbe", true, Json("""{"Value":"fresh"}"""))]);

            Assert.Equal("fresh", builder.Configuration["CShells:Shells:default:Features:SavedConfigurationProbe:Value"]);
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<IShellReloader>().ReloadAsync());
        }
        var next = await registry.GetOrActivateAsync("default");
        Assert.NotSame(first, next);
        Assert.Equal("fresh", next.ServiceProvider.GetRequiredService<SavedConfigurationProbe>().Value);
    }

    [Fact]
    public async Task A_reload_that_fails_reports_no_reloaded_shell_and_logs_its_cause()
    {
        // The c58c9f149..e2eb5433a witness saw an apply answer reloadedShellCount 0 with no cause anywhere: CShells reports
        // a failed reload as ReloadResult.Error, which the reloader discarded. It is now logged, and the count stays 0.
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = _directory });
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddJsonFile(_shellsPath, optional: false, reloadOnChange: false);
        builder.Services.AddSingleton<IWebHostEnvironment>(new FakeEnvironment(_directory));
        var logs = new RecordingLoggerProvider();
        builder.Logging.AddProvider(logs);
        builder.Services.AddModularityApi();
        builder.Services.AddCShells(shells => shells
            .WithAssemblies(typeof(SavedConfigurationProbeFeature).Assembly)
            .WithConfigurationProvider(builder.Configuration));
        using var host = builder.Build();
        var first = await host.Services.GetRequiredService<IShellRegistry>().GetOrActivateAsync("default");
        await using var scope = first.BeginScope();
        var store = scope.ServiceProvider.GetRequiredService<IShellFeatureConfigurationStore>();
        var before = await store.LoadAsync();
        await store.SaveAsync(before.Revision, [new FeatureConfigurationChange("FailingConfigurationProbe", true, Json("{}"))]);

        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<IShellReloader>().ReloadAsync());
        var entry = Assert.Single(logs.Entries, item => item.Category == typeof(ShellReloader).FullName);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains("default", entry.Message);
        Assert.Contains(FailingConfigurationProbeFeature.Cause, entry.Exception?.ToString() ?? "");
    }

    [Fact]
    public async Task SaveRefusesANonReloadableHostConfigurationBeforeWriting()
    {
        var root = Configuration();
        var context = new HostBuilderContext(new Dictionary<object, object>())
        {
            Configuration = new ShellConfiguration(new ShellSettings(new ShellId("default")), root)
        };
        var store = CreateStore(hostContext: context);
        var before = await store.LoadAsync();
        var contents = await File.ReadAllTextAsync(_shellsPath);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(before.Revision, []));

        Assert.Contains("must support reload", error.Message);
        Assert.Equal(contents, await File.ReadAllTextAsync(_shellsPath));
        Assert.Equal(before.Revision, (await store.LoadAsync()).Revision);
    }

    [Fact]
    public async Task SaveReportsThatTheFileWasSavedWhenHostReloadFails()
    {
        var provider = new FailingReloadProvider();
        var root = new ConfigurationRoot([provider]);
        _configurations.Add(root);
        var store = CreateStore(hostContext: new HostBuilderContext(new Dictionary<object, object>()) { Configuration = root });
        var before = await store.LoadAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync(before.Revision,
            [new FeatureConfigurationChange("NewFeature", true, Json("{}"))]));

        Assert.Contains("was saved, but host configuration reload failed", error.Message);
        Assert.IsType<InvalidDataException>(error.InnerException);
        Assert.True((await store.LoadAsync()).Features.ContainsKey("NewFeature"));
    }

    [Fact]
    public async Task SavePreservesUnknownEnabledFeatureAndSettingValuesWhenRoundTripped()
    {
        await WriteDefaultFeaturesAsync("""
            {"FutureFeature":{"Flag":false,"Limit":0,"Label":"","Optional":null},"Existing":{"FutureSetting":{"Mode":"next"}}}
            """);
        var document = JsonNode.Parse(await File.ReadAllTextAsync(_shellsPath))!.AsObject();
        document["Elsa"] = JsonNode.Parse("""{"Persistence":{"DefaultResource":"primary","Resources":{"primary":{"Provider":"PostgreSql","ConnectionName":"Shared"}}}}""");
        document["CShells"]!["Shells"]!["default"]!["Configuration"] =
            JsonNode.Parse("""{"Elsa":{"Persistence":{"Bindings":{"FutureFeature":"primary"}}}}""");
        await File.WriteAllTextAsync(_shellsPath, document.ToJsonString());
        var store = CreateStore();
        var snapshot = await store.LoadAsync();

        await store.SaveAsync(snapshot.Revision,
            snapshot.Features.Select(feature => new FeatureConfigurationChange(feature.Key, true, feature.Value)).ToArray());

        var reloaded = await store.LoadAsync();
        var future = reloaded.Features["FutureFeature"];
        Assert.False(future.GetProperty("Flag").GetBoolean());
        Assert.Equal(0, future.GetProperty("Limit").GetInt32());
        Assert.Equal("", future.GetProperty("Label").GetString());
        Assert.Equal(JsonValueKind.Null, future.GetProperty("Optional").ValueKind);
        Assert.Equal("next", reloaded.Features["Existing"].GetProperty("FutureSetting").GetProperty("Mode").GetString());
        var persisted = JsonNode.Parse(await File.ReadAllTextAsync(_shellsPath))!;
        Assert.Equal("Shared", (string?)persisted["Elsa"]?["Persistence"]?["Resources"]?["primary"]?["ConnectionName"]);
        Assert.Equal("primary", (string?)persisted["CShells"]?["Shells"]?["default"]?["Configuration"]?["Elsa"]?["Persistence"]?["Bindings"]?["FutureFeature"]);
    }

    [Fact]
    public async Task SaveRejectsStaleRevision()
    {
        var store = CreateStore();

        await Assert.ThrowsAsync<FeatureCatalogRevisionConflictException>(() =>
            store.SaveAsync("stale", []));
    }

    [Fact]
    public async Task LoadUsesResolvedShellSettingsId()
    {
        var snapshot = await CreateStore("tenant-a").LoadAsync();

        Assert.Equal("tenant-a", snapshot.ShellId);
        Assert.True(snapshot.Features.ContainsKey("TenantFeature"));
        Assert.False(snapshot.Features.ContainsKey("Existing"));
    }

    [Fact]
    public async Task LoadCarriesTheShellsConfigurationNodeWithNestedShapeIntact()
    {
        var snapshot = await CreateStore("tenant-a").LoadAsync();

        Assert.Equal(JsonValueKind.Object, snapshot.Configuration.ValueKind);
        Assert.Equal("baz", snapshot.Configuration.GetProperty("Foo").GetProperty("Bar").GetString());
    }

    [Fact]
    public async Task LoadFallsBackToAnEmptyObjectWhenTheShellHasNoConfigurationNode()
    {
        var snapshot = await CreateStore("default").LoadAsync();

        Assert.Equal(JsonValueKind.Object, snapshot.Configuration.ValueKind);
        Assert.Empty(snapshot.Configuration.EnumerateObject());
    }

    [Fact]
    public async Task LoadResolvesTheConfigurationNodeUsingTheSameCaseInsensitiveShellIdAsFeatures()
    {
        var snapshot = await CreateStore("Tenant-A").LoadAsync();

        Assert.True(snapshot.Features.ContainsKey("TenantFeature"));
        Assert.Equal("baz", snapshot.Configuration.GetProperty("Foo").GetProperty("Bar").GetString());
    }

    [Fact]
    public async Task LoadRejectsMissingShellConfigurationFile()
    {
        File.Delete(_shellsPath);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateStore().LoadAsync());

        Assert.Contains("Could not find shell configuration file", error.Message);
    }

    [Fact]
    public async Task LoadRejectsShellConfigurationWithoutFeatures()
    {
        await File.WriteAllTextAsync(_shellsPath, """{"CShells":{"Shells":{"default":{}}}}""");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateStore().LoadAsync());

        Assert.Contains("Features", error.Message);
    }

    [Fact]
    public async Task ChangingASecretValueChangesTheRevision()
    {
        await WriteDefaultFeaturesAsync(WithSeedAdminPassword("hunter2"));
        var before = await CreateStore().LoadAsync();

        await WriteDefaultFeaturesAsync(WithSeedAdminPassword("hunter3"));

        Assert.NotEqual(before.Revision, (await CreateStore().LoadAsync()).Revision);
        await Assert.ThrowsAsync<FeatureCatalogRevisionConflictException>(() => CreateStore().SaveAsync(before.Revision, []));
    }

    [Fact]
    public async Task RevisionIsStableAcrossLoadsAndStoreInstances()
    {
        var store = CreateStore();
        var revision = (await store.LoadAsync()).Revision;

        Assert.Equal(revision, (await store.LoadAsync()).Revision);
        Assert.Equal(revision, (await CreateStore().LoadAsync()).Revision);
    }

    [Fact]
    public async Task InstancesSharingARevisionKeyAcceptEachOthersRevision()
    {
        var revision = (await CreateStore(revisionKey: SharedRevisionKey).LoadAsync()).Revision;

        Assert.Equal(revision, (await CreateStore(revisionKey: SharedRevisionKey).LoadAsync()).Revision);
        Assert.NotEqual(revision, (await CreateStore().LoadAsync()).Revision);
        await CreateStore(revisionKey: SharedRevisionKey).SaveAsync(revision, []);
    }

    [Fact]
    public async Task RevisionCannotBeRecomputedFromTheConfigurationWithoutTheKey()
    {
        await WriteDefaultFeaturesAsync(WithSeedAdminPassword("hunter2"));
        // Everything a catalog reader can rebuild, here with the secret guessed right.
        var features = await ReadDefaultFeaturesSectionAsync();

        var withProcessKey = await CreateStore().LoadAsync();
        var withSharedKey = await CreateStore(revisionKey: SharedRevisionKey).LoadAsync();

        var unkeyed = Elsa.Serialization.Core.JsonHashInput.HashUtf8(features);
        Assert.NotEqual(unkeyed, withProcessKey.Revision);
        Assert.NotEqual(unkeyed, withSharedKey.Revision);
        // The same input reproduces the revision once the key is known, so the key is the only thing the guess lacks.
        Assert.Equal(Convert.ToHexStringLower(Elsa.Serialization.Core.JsonHashInput.HashKeyedUtf8(features, Encoding.UTF8.GetBytes(SharedRevisionKey))), withSharedKey.Revision);
    }

    public ValueTask DisposeAsync()
    {
        foreach (var configuration in _configurations)
            (configuration as IDisposable)?.Dispose();
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);

        return ValueTask.CompletedTask;
    }

    private JsonShellFeatureConfigurationStore CreateStore(string shellId = "default", string? revisionKey = null, HostBuilderContext? hostContext = null) =>
        new(
            new FakeEnvironment(_directory),
            new ShellSettings(new ShellId(shellId)),
            Options.Create(new FeatureManagementOptions
            {
                ShellsJsonPath = _shellsPath,
                RevisionKey = revisionKey
            }),
            hostContext ?? new HostBuilderContext(new Dictionary<object, object>()) { Configuration = Configuration() });

    private IConfigurationRoot Configuration()
    {
        var root = new ConfigurationBuilder().AddJsonFile(_shellsPath, optional: true, reloadOnChange: false).Build();
        _configurations.Add(root);
        return root;
    }

    private static string WithSeedAdminPassword(string password) =>
        $$$"""{"FoundationIdentityAspNetCoreIdentityEntityFrameworkCore":{"SeedAdminPassword":"{{{password}}}"},"ModularityApi":{}}""";

    private Task WriteDefaultFeaturesAsync(string features) =>
        File.WriteAllTextAsync(_shellsPath, """{"CShells":{"Shells":{"default":{"Features":""" + features + "}}}}");

    // The features section as the store reads it: parsed, then written indented with web defaults.
    private async Task<byte[]> ReadDefaultFeaturesSectionAsync()
    {
        var document = JsonNode.Parse(await File.ReadAllTextAsync(_shellsPath))!;
        var features = document["CShells"]!["Shells"]!["default"]!["Features"]!;
        return Encoding.UTF8.GetBytes(features.ToJsonString(new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
    }

    private static JsonElement Json(string json) =>
        JsonDocument.Parse(json).RootElement.Clone();

    private sealed class FakeEnvironment(string contentRootPath) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "Tests";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = contentRootPath;
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ContentRootPath { get; set; } = contentRootPath;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [ShellFeature("SavedConfigurationProbe")]
    public sealed class SavedConfigurationProbeFeature : IShellFeature
    {
        public string Value { get; set; } = "";
        public void ConfigureServices(IServiceCollection services) => services.AddSingleton(new SavedConfigurationProbe(Value));
    }

    public sealed record SavedConfigurationProbe(string Value);

    [ShellFeature("FailingConfigurationProbe")]
    public sealed class FailingConfigurationProbeFeature : IShellFeature
    {
        internal const string Cause = "qualification-probe-configuration-failure";
        public void ConfigureServices(IServiceCollection services) => throw new InvalidOperationException(Cause);
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        public List<(string Category, LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];
        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);
        public void Dispose() { }
        private sealed class Logger(RecordingLoggerProvider owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            { lock (owner.Entries) owner.Entries.Add((category, logLevel, formatter(state, exception), exception)); }
        }
    }

    private sealed class FailingReloadProvider : ConfigurationProvider
    {
        private bool _loaded;
        public override void Load()
        {
            if (_loaded) throw new InvalidDataException("Fixture host reload failure.");
            _loaded = true;
        }
    }
}
