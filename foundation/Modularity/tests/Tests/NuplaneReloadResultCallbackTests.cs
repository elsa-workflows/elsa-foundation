using CShells.Lifecycle;
using CShells.Nuplane;
using Elsa.Persistence.Schema;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Modularity.Tests;

public sealed class NuplaneReloadResultCallbackTests
{
    [Fact(DisplayName = "A host reports mixed reload results with an actionable refusal and the original ordinary exception")]
    public async Task Callback_ReportsMixedResults_AndPreservesOrdinaryException()
    {
        using var configuration = NuplaneHostTestComposition.CreateConfiguration("true");
        var logger = new CapturingLogger();
        using var services = NuplaneHostTestComposition.BuildProfile(configuration, logger);
        var callback = services.GetRequiredService<IOptionsMonitor<NuplaneIntegrationOptions>>().CurrentValue.OnReloadResults!;
        var ordinaryFailure = new InvalidOperationException("private connection string");
        ReloadResult[] results =
        [
            new("healthy", null, null, null),
            new("orders", null, null, new AggregateException(new InvalidOperationException("wrapper", new PendingRefusal()))),
            new("broken", null, null, ordinaryFailure)
        ];

        await callback(results, CancellationToken.None);

        Assert.Contains(logger.Entries, entry => entry is { Level: LogLevel.Information } && entry.Message.Contains("Reloaded 1 active shell(s)", StringComparison.Ordinal));
        var refusal = Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.Contains("orders", refusal.Message, StringComparison.Ordinal);
        Assert.Contains($"--host \"{Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)}\" --modules Orders", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(IEfModuleRefusal.HostPlaceholder, refusal.Message, StringComparison.Ordinal);
        var errorIndex = logger.Entries.ToList().FindIndex(entry => entry.Level == LogLevel.Error);
        Assert.True(errorIndex >= 0);
        Assert.Same(ordinaryFailure, logger.Exceptions[errorIndex]);
        Assert.Contains("broken", logger.Entries[errorIndex].Message, StringComparison.Ordinal);
        Assert.DoesNotContain("private connection string", logger.Entries[errorIndex].Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "A host reports all failed shells without counting a reload as successful")]
    public async Task Callback_ReportsAllFailedResults_WithZeroSuccessfulReloads()
    {
        using var configuration = NuplaneHostTestComposition.CreateConfiguration("true");
        var logger = new CapturingLogger();
        using var services = NuplaneHostTestComposition.BuildProfile(configuration, logger);
        var callback = services.GetRequiredService<IOptionsMonitor<NuplaneIntegrationOptions>>().CurrentValue.OnReloadResults!;
        var first = new InvalidOperationException("first failure");
        var second = new InvalidOperationException("second failure");

        await callback(
        [
            new("first", null, null, first),
            new("second", null, null, second)
        ], CancellationToken.None);

        Assert.Contains(logger.Entries, entry => entry is { Level: LogLevel.Information } && entry.Message.Contains("Reloaded 0 active shell(s)", StringComparison.Ordinal));
        Assert.Equal(2, logger.Entries.Count(entry => entry.Level == LogLevel.Error));
        Assert.Equal(new Exception[] { first, second }, logger.Exceptions.Where(exception => exception is not null).Cast<Exception>());
    }

    [Fact(DisplayName = "A host substitutes the host path for a refusal from a private contract copy")]
    public async Task Callback_RecognizesForeignRefusal_AndSubstitutesHostDirectory()
    {
        using var configuration = NuplaneHostTestComposition.CreateConfiguration("true");
        var logger = new CapturingLogger();
        using var services = NuplaneHostTestComposition.BuildProfile(configuration, logger);
        var callback = services.GetRequiredService<IOptionsMonitor<NuplaneIntegrationOptions>>().CurrentValue.OnReloadResults!;
        var foreign = FoundationHostReloadEndpointTests.ForeignRefusal.Create(
            $"Apply this refusal with dotnet elsa persistence apply --host {IEfModuleRefusal.HostPlaceholder} --modules Orders --provider Sqlite --connection-env ELSA_EF_CONNECTION.");

        await callback([new ReloadResult("orders", null, null, foreign)], CancellationToken.None);

        var warning = Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.Contains("orders", warning.Message, StringComparison.Ordinal);
        Assert.Contains($"--host \"{Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)}\" --modules Orders --provider Sqlite", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(IEfModuleRefusal.HostPlaceholder, warning.Message, StringComparison.Ordinal);
    }

    private sealed class PendingRefusal() : InvalidOperationException(
        $"EF module 'Orders' has pending migrations. Apply them out of process: dotnet elsa persistence apply --host {IEfModuleRefusal.HostPlaceholder} --modules Orders"), IEfModuleRefusal
    {
        public string Module => "Orders";

        public string Code => IEfModuleRefusal.PendingMigrationsCode;

        public IReadOnlyList<string> PendingMigrations => ["20260930_One"];

        public string? Command => $"dotnet elsa persistence apply --host {IEfModuleRefusal.HostPlaceholder} --modules Orders";
    }
}
