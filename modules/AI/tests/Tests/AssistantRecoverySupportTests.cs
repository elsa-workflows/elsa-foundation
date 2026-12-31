using Elsa.AI.Api;
using Elsa.AI.Core;
using System.Text.Json;
using Elsa.Api.AspNetCore;
using Elsa.AI.Core.Storage;
using Elsa.AI.Core.Turns;
using Elsa.AI.Core.Sessions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Elsa.AI.Tests;

/// <summary>
/// #3441 self-review rounds 1 and 2 (S2, P3-1): a composition reports what a restart does to its sessions. Bootstrap names
/// it, and a durable store configured into a composition that cannot use it fails activation instead of running partly durable.
/// </summary>
public sealed class AssistantRecoverySupportTests
{
    [Theory]
    [InlineData("default", "processLifetime")]
    [InlineData("durable", "durable")]
    [InlineData("durable-replaced-pauses", "unsupported")]
    [InlineData("default-replaced-pauses", "unsupported")]
    public async Task Bootstrap_reports_what_a_restart_does_to_the_compositions_sessions(string composition, string expected)
    {
        using var harness = Harness(composition);

        var (status, body) = await AssistantRecoveryApi.SendAsync(harness.Host, "Bootstrap", AssistantRecoveryApi.Principal("actor-1", "tenant-1"));

        Assert.Equal(200, status);
        Assert.Equal(expected, JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("recovery").GetString());
    }

    [Fact]
    public async Task Bootstrap_reports_unsupported_when_the_composition_cannot_be_evaluated()
    {
        using var harness = new AssistantRestartHarness(configure: services =>
        {
            services.AddRouting().AddAssistantEndpoints();
            services.Replace(ServiceDescriptor.Singleton<IAssistantTurnStateStore>(_ => throw new InvalidOperationException("The paused-turn store is misconfigured.")));
        });

        var (status, body) = await AssistantRecoveryApi.SendAsync(harness.Host, "Bootstrap", AssistantRecoveryApi.Principal("actor-1", "tenant-1"));

        Assert.Equal(200, status);
        var data = JsonDocument.Parse(body).RootElement.GetProperty("data");
        Assert.Equal("unsupported", data.GetProperty("recovery").GetString());
        Assert.True(data.GetProperty("enabled").GetBoolean());
    }

    [Theory]
    [InlineData("durable-replaced-pauses", true)]
    [InlineData("durable", false)]
    [InlineData("default-replaced-pauses", false)]
    public void Startup_refuses_a_configured_durable_store_that_the_composition_cannot_use_for_recovery(string composition, bool refused)
    {
        using var harness = Harness(composition);
        var validator = new AssistantDurableRecoveryValidator(harness.Host.Services.GetRequiredService<IServiceScopeFactory>(), new ListLogger());

        var failure = Record.Exception(validator.Validate);

        if (!refused)
        {
            Assert.Null(failure);
            return;
        }
        var diagnostic = Assert.IsType<InvalidOperationException>(failure).Message;
        Assert.Contains("durable", diagnostic, StringComparison.Ordinal);
        Assert.Contains(typeof(IAssistantTurnStateStore).Name, diagnostic, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Host_startup_runs_the_recovery_check()
    {
        using var harness = Harness("durable-replaced-pauses");
        var lifecycle = Assert.Single(harness.Host.Services.GetServices<IHostedService>().OfType<AssistantLifecycle>());

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => lifecycle.StartAsync(CancellationToken.None));

        Assert.Contains(nameof(IAssistantTurnStateStore), failure.Message, StringComparison.Ordinal);
    }

    private static AssistantRestartHarness Harness(string composition)
    {
        Func<TimeProvider, IAssistantSessionRecordStore>? store = composition.StartsWith("durable", StringComparison.Ordinal)
            // Any fencing store other than the process-lifetime default counts as a durable selection.
            ? clock => new FaultingRecordStore(new InMemoryAssistantSessionRecordStore(clock))
            : null;
        return new AssistantRestartHarness(store, services =>
        {
            services.AddRouting().AddAssistantEndpoints();
            if (composition.EndsWith("replaced-pauses", StringComparison.Ordinal))
                services.Replace(ServiceDescriptor.Singleton<IAssistantTurnStateStore>(_ => new InMemoryAssistantTurnStateStore()));
        });
    }

    private sealed class ListLogger : ILogger<AssistantDurableRecoveryValidator>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }
}
