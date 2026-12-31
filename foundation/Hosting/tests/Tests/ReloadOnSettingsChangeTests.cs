using System.Text.Json;
using CShells.DependencyInjection;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Foundation.Hosting.Reloading;
using Elsa.Locking.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Foundation.Hosting.Tests;

/// <summary>A host that takes over a change of its settings files by itself.</summary>
public sealed class ReloadOnSettingsChangeTests : IAsyncLifetime
{
    private readonly string _file = Path.Join(Path.GetTempPath(), $"elsa-settings-{Guid.NewGuid():N}.json");
    private readonly FakeTimeProvider _clock = new();
    private readonly ClusterLock _lock = new();
    private readonly Starting _starting = new();
    private WebApplication _app = null!;
    private ReloadOnSettingsChange _watch = null!;
    private IShellRegistry _registry = null!;

    public async Task InitializeAsync()
    {
        Write("one");
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddJsonFile(_file, optional: false, reloadOnChange: false);
        builder.Configuration["Elsa:Shells:ReloadOnSettingsChange"] = "true";
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.Services.AddSingleton<IDistributedLockProvider>(_lock);
        builder.Services.AddSingleton(_starting);
        builder.Services.AddShellInitializer<RunWhileStarting>(LifecyclePhase.Prepare, order: -500);
        builder.AddNuplaneHostIntegration();
        builder.AddFoundationShellHosting(shells => shells.WithAssemblyContaining<GreetingFeature>());
        _app = builder.Build();
        _watch = _app.Services.GetServices<IHostedService>().OfType<ReloadOnSettingsChange>().Single();
        _registry = _app.Services.GetRequiredService<IShellRegistry>();
        await _registry.GetOrActivateAsync("default");
    }

    public async Task DisposeAsync()
    {
        await _registry.DrainAsync(_registry.GetActive("default")!);
        await _app.DisposeAsync();
        File.Delete(_file);
    }

    [Fact]
    public async Task A_change_takes_effect_once_the_file_is_the_same_twice()
    {
        Write("two");
        await _watch.CheckAsync(default);
        Assert.Equal("one", Greeting);

        await _watch.CheckAsync(default);
        Assert.Equal("two", Greeting);

        var reloaded = _registry.GetActive("default");
        await _watch.CheckAsync(default);
        Assert.Same(reloaded, _registry.GetActive("default"));
    }

    [Fact]
    public async Task Without_an_edit_nothing_is_reloaded_also_when_the_application_sets_a_value_in_code()
    {
        await CheckTwiceAsync();
        _app.Configuration["ConnectionStrings:Elsa"] = "set in code";
        await CheckTwiceAsync();

        Assert.Equal(0, _lock.Taken);
    }

    [Fact]
    public async Task A_removed_setting_takes_effect()
    {
        await File.WriteAllTextAsync(_file, """{ "CShells": { "Shells": { "default": { "Features": { "TestGreeting": {} } } } } }""");
        await CheckTwiceAsync();
        Assert.Equal("", Greeting);
    }

    [Fact]
    public async Task A_change_while_the_shell_starts_is_not_missed()
    {
        Write("two");
        _starting.Run = () =>
        {
            _starting.Run = null;
            Write("three");
            ((IConfigurationRoot)_app.Configuration).Reload();
        };
        await CheckTwiceAsync();
        Assert.Equal("two", Greeting);

        await CheckTwiceAsync();
        Assert.Equal("three", Greeting);
    }

    [Fact]
    public async Task A_half_written_file_changes_nothing()
    {
        await File.WriteAllTextAsync(_file, """{ "CShells": { """);
        await CheckTwiceAsync();
        Assert.Equal("one", Greeting);

        Write("two");
        await CheckTwiceAsync();
        Assert.Equal("two", Greeting);
    }

    [Fact]
    public async Task A_refused_setting_leaves_the_shell_as_it_is_and_is_tried_again_after_a_minute()
    {
        Write(GreetingFeature.Refused);
        await CheckTwiceAsync();
        await _watch.CheckAsync(default);
        Assert.Equal("one", Greeting);
        Assert.Equal(1, _lock.Taken);

        _clock.Advance(ReloadOnSettingsChange.RetryDelay);
        await _watch.CheckAsync(default);
        Assert.Equal(2, _lock.Taken);
        Assert.False(_app.Services.GetRequiredService<ShellReload>().Last!.Succeeded);

        Write("two");
        await CheckTwiceAsync();
        Assert.Equal("two", Greeting);
    }

    [Fact]
    public async Task A_shell_that_goes_on_refusing_leaves_the_others_alone()
    {
        await File.WriteAllTextAsync(_file, Shells("one", "one"));
        await CheckTwiceAsync();
        var other = await _registry.GetOrActivateAsync("other");
        try
        {
            await File.WriteAllTextAsync(_file, Shells("two", GreetingFeature.Refused));
            await CheckTwiceAsync();
            Assert.Equal("two", Greeting);
            var reloaded = _registry.GetActive("default");
            var taken = _lock.Taken;

            _clock.Advance(ReloadOnSettingsChange.RetryDelay);
            await _watch.CheckAsync(default);
            Assert.Equal(taken + 1, _lock.Taken);
            Assert.Same(reloaded, _registry.GetActive("default"));
            Assert.Same(other, _registry.GetActive("other"));
        }
        finally
        {
            await _registry.DrainAsync(other);
        }

        static string Shells(string first, string second) => $$"""
            { "CShells": { "Shells": {
                "default": { "Features": { "TestGreeting": { "Text": "{{first}}" } } },
                "other": { "Features": { "TestGreeting": { "Text": "{{second}}" } } } } } }
            """;
    }

    [Fact]
    public async Task The_host_tells_which_shells_use_the_settings_in_its_files()
    {
        _app.MapModuleManagementApi(new ModuleManagementOptions { Enabled = true, ApiKey = "key" }, "Tests");
        Assert.True((await StateAsync()).GetProperty("inEffect").GetBoolean());

        Write("two");
        var changed = await StateAsync();
        Assert.False(changed.GetProperty("inEffect").GetBoolean());
        Assert.NotEqual(changed.GetProperty("version").GetString(), changed.GetProperty("shells").GetProperty("default").GetString());
        Assert.Equal(JsonValueKind.Null, changed.GetProperty("lastReload").ValueKind);

        await CheckTwiceAsync();
        var reloaded = await StateAsync();
        Assert.True(reloaded.GetProperty("inEffect").GetBoolean());
        Assert.True(reloaded.GetProperty("lastReload").GetProperty("succeeded").GetBoolean());

        async Task<JsonElement> StateAsync()
        {
            var endpoint = ((IEndpointRouteBuilder)_app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
                .Single(endpoint => endpoint.RoutePattern.RawText == "/_module-management/settings");
            var context = new DefaultHttpContext { RequestServices = _app.Services };
            context.Request.Method = HttpMethods.Get;
            context.Request.Headers[ModuleManagementOptions.ApiKeyHeader] = "key";
            context.Response.Body = new MemoryStream();
            await endpoint.RequestDelegate!(context);
            context.Response.Body.Position = 0;
            return await JsonSerializer.DeserializeAsync<JsonElement>(context.Response.Body);
        }
    }

    [Fact]
    public async Task A_host_waits_until_the_host_before_it_has_reloaded()
    {
        await _lock.Turn.WaitAsync();
        Write("two");
        await _watch.CheckAsync(default);
        var waiting = _watch.CheckAsync(default);
        Assert.False(waiting.IsCompleted);
        Assert.Equal("one", Greeting);

        _lock.Turn.Release();
        await waiting;
        Assert.Equal("two", Greeting);
        Assert.Equal(1, _lock.Turn.CurrentCount);
    }

    [Fact]
    public void It_is_off_unless_the_host_turns_it_on() =>
        Assert.False(ReloadOnSettingsChange.IsEnabled(new ConfigurationBuilder().Build()));

    private string Greeting => _registry.GetActive("default")!.ServiceProvider.GetRequiredService<Greeting>().Text;

    private async Task CheckTwiceAsync()
    {
        await _watch.CheckAsync(default);
        await _watch.CheckAsync(default);
    }

    private void Write(string greeting) => File.WriteAllText(_file,
        $$"""{ "CShells": { "Shells": { "default": { "Features": { "TestGreeting": { "Text": "{{greeting}}" } } } } } }""");

    private sealed class ClusterLock : IDistributedLockProvider
    {
        public SemaphoreSlim Turn { get; } = new(1, 1);
        public int Taken { get; private set; }

        public async ValueTask<IDistributedSynchronizationHandle> AcquireLockAsync(string name, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            await Turn.WaitAsync(cancellationToken);
            Taken++;
            return new Handle(Turn);
        }

        public IDistributedSynchronizationHandle TryAcquireLock(string name, TimeSpan? timeout = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<IDistributedSynchronizationHandle?> TryAcquireLockAsync(string name, TimeSpan? timeout = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        private sealed class Handle(SemaphoreSlim turn) : IDistributedSynchronizationHandle
        {
            public CancellationToken HandleLostToken => CancellationToken.None;
            public void Dispose() => turn.Release();
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}

/// <summary>What a test does while a shell starts.</summary>
public sealed class Starting
{
    public Action? Run { get; set; }
}

public sealed class RunWhileStarting(Starting starting) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        starting.Run?.Invoke();
        return Task.CompletedTask;
    }
}

public sealed record Greeting(string Text);

[ShellFeature("TestGreeting")]
public sealed class GreetingFeature : IShellFeature
{
    public const string Refused = "refused";

    public string Text { get; set; } = "";

    public void ConfigureServices(IServiceCollection services)
    {
        if (Text == Refused) throw new InvalidOperationException("This greeting is refused.");
        services.AddSingleton(new Greeting(Text));
    }
}
