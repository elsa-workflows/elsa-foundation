using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Elsa3.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using Xunit.Abstractions;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// Spec 1254 SC-001 and SC-002: an Elsa 3 definition with <c>Elsa.Log</c> steps imports, publishes and runs on a host
/// that has no host-written activity, and the entries reach the host's logging. The real path: import, publish, the
/// Jint engine for the script inputs, and the host's own logger factory.
/// </summary>
public sealed class LogRunTests(ITestOutputHelper output)
{
    [Fact(Skip = "#6664: publishing the imported workflow returns 409 definition_unsupported because the kernel host does not run Log ('Log does not run on this host in release 1').")]
    public async Task An_imported_definition_with_Log_steps_publishes_and_writes_its_entries_to_the_host_s_logging()
    {
        var entries = new CapturedEntries();
        await using var host = await Elsa3ImportHost.StartAsync(configureServices: services => services.AddSingleton<ILoggerProvider>(entries));

        var import = await host.ImportSelectionAsync("import-acme-log", ["acme-log"]);
        Assert.True(import.Apply.StatusCode == HttpStatusCode.Created, import.Apply.Body.ToJsonString());
        var warnings = (import.Apply.Body["warnings"]?.AsArray() ?? []).Select(warning => (string?)warning!["code"]).ToArray();
        // One destination warning per Log step, and the by-name warning for the step that binds arguments.
        Assert.Equal(2, warnings.Count(code => code == Elsa3ActivityDiagnosticCodes.LogDestination));
        Assert.Equal(1, warnings.Count(code => code == Elsa3ActivityDiagnosticCodes.LogArgumentsByName));

        var workflow = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(import.Item("acme-log-v1"), "workflowVersionId"));
        var run = await host.RunAsync(workflow);
        output.WriteLine(run.Describe());

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());

        var failure = Assert.Single(entries.All, entry => entry.Category == "Process");
        Assert.Equal((LogLevel.Error, "Acme order 42 failed"), (failure.Level, failure.Text));
        Assert.Equal("north", failure.Scope["AcmeTenant"]);
        Assert.Equal(42L, failure.Scope["AcmeOrderId"]);
        Assert.False(string.IsNullOrWhiteSpace(failure.Scope["WorkflowInstanceId"] as string));

        var order = Assert.Single(entries.All, entry => entry.Category == "Acme.Orders");
        Assert.Equal((LogLevel.Information, "Acme order 42 from acme"), (order.Level, order.Text));
        Assert.Equal(failure.Scope["WorkflowInstanceId"], order.Scope["WorkflowInstanceId"]);
    }

    private sealed record Entry(LogLevel Level, string Category, string Text, IReadOnlyDictionary<string, object?> Scope);

    private sealed class CapturedEntries : ILoggerProvider, ISupportExternalScope
    {
        private readonly ConcurrentQueue<Entry> _entries = new();
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

        public IReadOnlyCollection<Entry> All => _entries;

        public ILogger CreateLogger(string categoryName) => new Capturing(this, categoryName);
        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;
        public void Dispose() { }

        private sealed class Capturing(CapturedEntries owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => owner._scopes.Push(state);

            // Only the two categories the fixture writes: the host's own entries are not this test's subject.
            public bool IsEnabled(LogLevel logLevel) => category is "Process" or "Acme.Orders";

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel))
                    return;
                var scope = new Dictionary<string, object?>(StringComparer.Ordinal);
                owner._scopes.ForEachScope((item, target) =>
                {
                    if (item is IEnumerable<KeyValuePair<string, object?>> pairs)
                        foreach (var pair in pairs)
                            target[pair.Key] = pair.Value;
                }, scope);
                owner._entries.Enqueue(new Entry(logLevel, category, formatter(state, exception), scope));
            }
        }
    }
}
