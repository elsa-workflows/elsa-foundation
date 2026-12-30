using Elsa.Foundation.Identity.Core.Security;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Foundation.Identity.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.Foundation.Identity.Tests;

public sealed class AuditEventLoggingTests
{
    [Fact]
    public async Task An_audit_event_reaches_the_host_log_with_each_part_as_an_attribute()
    {
        var log = new CapturedLog();
        // What an operator sets to export the audit events and otherwise only warnings.
        await using var services = new ServiceCollection()
            .AddLogging(logging => logging.AddProvider(log).SetMinimumLevel(LogLevel.Warning).AddFilter("Elsa.Audit", LogLevel.Information))
            .AddFoundationIdentityAbstractions()
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<AuditEventPublisher>().PublishAsync(AuditEventCategory.DataAccess, "values.read",
            AuditEventOutcome.Denied, "user-1", "run-1\nOutcome=\"Success\"", "tenant-1", new Dictionary<string, string> { ["RequestId"] = "request-1" });

        var (category, level, attributes, message) = Assert.Single(log.Entries);
        Assert.Equal(("Elsa.Audit", LogLevel.Information), (category, level));
        // An id from a request can't add a line or a part to a plain text log.
        Assert.DoesNotContain('\n', message);
        Assert.Contains("""Outcome="Denied" Actor="user-1" Target="run-1\nOutcome=\"Success\"" TenantId="tenant-1" """, message);
        Assert.Equal(
            ("DataAccess", "values.read", "Denied", "user-1", "run-1\nOutcome=\"Success\"", "tenant-1", "request-1"),
            (attributes["AuditCategory"], attributes["Action"], attributes["Outcome"], attributes["Actor"], attributes["Target"],
                attributes["TenantId"], attributes["RequestId"]));
    }

    private sealed class CapturedLog : ILoggerProvider
    {
        public List<(string Category, LogLevel Level, IReadOnlyDictionary<string, object?> Attributes, string Message)> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, Entries);

        public void Dispose()
        {
        }

        private sealed class Logger(string category, List<(string, LogLevel, IReadOnlyDictionary<string, object?>, string)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Add((category, logLevel, new Dictionary<string, object?>(Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, object?>>>(state)),
                    formatter(state, exception)));
        }
    }
}
