using Elsa.Persistence.Core.Extensions;
using Elsa.Testing;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class UnusedRuntimeDataCleanupTests
{
    private readonly Data _data = new();
    private readonly FakeTimeProvider _clock = new();
    private readonly RecordingLogger<UnusedRuntimeDataCleanup> _logs = new();

    [Fact]
    public async Task Goes_through_all_pages_and_again_after_an_hour()
    {
        await RunAsync(() =>
        {
            Assert.Equal(["executables:", "executables:page-1", "deliveries", "deliveries"], _data.Calls);
            _clock.Advance(TimeSpan.FromMinutes(59));
            Assert.Equal(4, _data.Calls.Count);
            _clock.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal(5, _data.Calls.Count);
        });

        Assert.Contains("Deleted 3 unused workflow executables", Assert.Single(_logs.Entries).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Goes_on_after_a_failure_and_reports_it()
    {
        _data.Failure = new InvalidOperationException("Broken.");

        await RunAsync(() =>
        {
            Assert.Equal(["deliveries", "deliveries"], _data.Calls);
            _clock.Advance(TimeSpan.FromHours(1));
            Assert.Equal("executables:", _data.Calls[2]);
        });

        Assert.Equal(LogLevel.Warning, _logs.Entries[0].Level);
    }

    // Everything but a wait on the clock completes at once here, so each advance of the clock runs one page.
    private async Task RunAsync(Action check)
    {
        await using var services = new ServiceCollection().AddPersistenceCore().AddSingleton<IUnusedRuntimeData>(_data).BuildServiceProvider();
        using var stop = new CancellationTokenSource();
        var run = new UnusedRuntimeDataCleanup(services.GetRequiredService<IServiceScopeFactory>(), new("tenant"), _clock, _logs).RunAsync(stop.Token);
        // The events that waited while no node ran are delivered first.
        _clock.Advance(TimeSpan.FromSeconds(299));
        Assert.Empty(_data.Calls);
        _clock.Advance(TimeSpan.FromSeconds(1));
        for (var page = 0; page < 5; page++) _clock.Advance(TimeSpan.FromMilliseconds(100));
        check();
        await stop.CancelAsync();
        await run;
    }

    private sealed class Data : IUnusedRuntimeData
    {
        internal List<string> Calls { get; } = [];
        internal Exception? Failure { get; set; }

        public Task<(int Deleted, string? Next)> DeleteExecutablesAsync(string? after, int limit, CancellationToken token)
        {
            if (Failure is { } failure)
            {
                Failure = null;
                throw failure;
            }
            Calls.Add("executables:" + after);
            return Task.FromResult(after is null ? (2, "page-1") : (1, (string?)null));
        }

        public Task<bool> DeleteDeliveriesAsync(int limit, CancellationToken token)
        {
            Calls.Add("deliveries");
            return Task.FromResult(Calls.Count(call => call == "deliveries") == 1);
        }
    }
}
