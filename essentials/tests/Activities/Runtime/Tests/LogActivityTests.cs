using System.Text.Json;
using Elsa.Activities.Primitives.Activities;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.ActivityExecutions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elsa.Activities.Runtime.Tests;

/// <summary>
/// Spec 1254: the <c>Log</c> activity writes one entry to the host's logging and never fails its workflow. The entries
/// are read from a real <see cref="LoggerFactory"/>, so the text is what Microsoft.Extensions.Logging formats.
/// </summary>
public sealed class LogActivityTests
{
    [Fact]
    public async Task A_message_alone_is_written_at_Information_in_category_Process()
    {
        var entries = await RunAsync(log => log.Message = "Acme order received");

        var entry = Assert.Single(entries);
        Assert.Equal((LogLevel.Information, "Process", "Acme order received"), (entry.Level, entry.Category, entry.Text));
    }

    [Fact]
    public async Task Level_and_category_are_the_entry_s()
    {
        var entries = await RunAsync(log =>
        {
            log.Message = "Acme stock low";
            log.Level = LogLevel.Warning;
            log.Category = "Acme.Orders";
        });

        var entry = Assert.Single(entries);
        Assert.Equal((LogLevel.Warning, "Acme.Orders"), (entry.Level, entry.Category));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task A_blank_category_is_Process(string? category)
    {
        var entries = await RunAsync(log => log.Category = category);

        Assert.Equal("Process", Assert.Single(entries).Category);
    }

    [Fact]
    public async Task A_missing_message_is_an_empty_message()
    {
        var entries = await RunAsync(_ => { });

        Assert.Equal(string.Empty, Assert.Single(entries).Text);
    }

    [Fact]
    public async Task An_object_fills_the_placeholders_by_name()
    {
        var entries = await RunAsync(log =>
        {
            log.Message = "Acme order {OrderId} from {Customer}";
            log.Arguments = Json("""{ "Customer": "acme", "OrderId": 42 }""");
        });

        var entry = Assert.Single(entries);
        Assert.Equal("Acme order 42 from acme", entry.Text);
        Assert.Equal(42L, entry.Values["OrderId"]);
        Assert.Equal("acme", entry.Values["Customer"]);
    }

    [Fact]
    public async Task A_list_fills_the_placeholders_by_position()
    {
        var entries = await RunAsync(log =>
        {
            log.Message = "Acme order {OrderId} from {Customer}";
            log.Arguments = Json("""[42, "acme", "ignored"]""");
        });

        Assert.Equal("Acme order 42 from acme", Assert.Single(entries).Text);
    }

    [Fact]
    public async Task A_string_that_holds_a_JSON_object_is_that_object()
    {
        var entries = await RunAsync(log =>
        {
            log.Message = "Acme order {OrderId}";
            log.Arguments = JsonSerializer.SerializeToElement("""{"OrderId":42}""");
        });

        Assert.Equal("Acme order 42", Assert.Single(entries).Text);
    }

    [Fact]
    public async Task Any_other_single_value_is_the_first_value()
    {
        var entries = await RunAsync(log =>
        {
            log.Message = "Acme order {OrderId}";
            log.Arguments = JsonSerializer.SerializeToElement("A-42");
        });

        Assert.Equal("Acme order A-42", Assert.Single(entries).Text);
    }

    [Fact]
    public async Task A_placeholder_without_a_value_is_null_and_the_step_completes()
    {
        var entries = await RunAsync(log =>
        {
            log.Message = "Acme order {OrderId} from {Customer}";
            log.Arguments = Json("""{ "OrderId": 42 }""");
        });

        Assert.Equal("Acme order 42 from (null)", Assert.Single(entries).Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("null")]
    public async Task Without_arguments_the_message_is_written_as_it_is(string? arguments)
    {
        const string message = """Acme payload {"id":42} for {Customer}""";

        var entries = await RunAsync(log =>
        {
            log.Message = message;
            log.Arguments = arguments is null ? null : Json(arguments);
        });

        Assert.Equal(message, Assert.Single(entries).Text);
    }

    [Fact]
    public async Task Format_alignment_escaped_braces_and_capture_hints_are_read_as_the_logger_reads_them()
    {
        var entries = await RunAsync(log =>
        {
            log.Message = "{{Acme}} {@Order} costs {Total:0.00} for {Customer,6}";
            log.Arguments = Json("""{ "Order": { "id": 42 }, "Total": 12.5, "Customer": "acme" }""");
        });

        Assert.Equal("""{Acme} {"id":42} costs 12.50 for   acme""", Assert.Single(entries).Text);
    }

    [Fact]
    public async Task A_message_without_placeholders_is_written_as_it_is_also_with_arguments()
    {
        var entries = await RunAsync(log =>
        {
            log.Message = "Use {{braces}} for Acme";
            log.Arguments = Json("""{ "OrderId": 42 }""");
        });

        Assert.Equal("Use {{braces}} for Acme", Assert.Single(entries).Text);
    }

    [Fact]
    public async Task An_object_value_keeps_its_own_characters()
    {
        var entries = await RunAsync(log =>
        {
            log.Message = "Acme customer {Customer}";
            log.Arguments = Json("""{ "Customer": { "name": "Zoë <north>" } }""");
        });

        Assert.Equal("""Acme customer {"name":"Zoë <north>"}""", Assert.Single(entries).Text);
    }

    [Theory]
    [InlineData("""Acme payload {"id":{OrderId}}""")]
    [InlineData("Acme {OrderId} }")]
    public async Task A_template_the_logger_rejects_loses_the_entry_reports_it_and_completes(string message)
    {
        var provider = new CapturingProvider();

        var transition = await ExecuteAsync(provider, null, log =>
        {
            log.Message = message;
            log.Arguments = Json("""{ "OrderId": 42 }""");
        });

        Assert.IsNotAssignableFrom<IActivityFaultTransition>(transition);
        var report = Assert.Single(provider.Entries);
        Assert.Equal((LogLevel.Error, typeof(Log).FullName), (report.Level, report.Category));
        Assert.DoesNotContain("Acme", report.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Attributes_and_the_workflow_instance_id_are_the_entry_s_scope()
    {
        var entries = await RunAsync(log =>
        {
            log.Message = "Acme order received";
            log.Attributes = new Dictionary<string, JsonElement>
            {
                ["AcmeTenant"] = JsonSerializer.SerializeToElement("north"),
                ["AcmeLines"] = Json("[1,2]"),
                ["AcmeUrgent"] = JsonSerializer.SerializeToElement(true),
                ["WorkflowInstanceId"] = JsonSerializer.SerializeToElement("the author's own"),
            };
        });

        var scope = Assert.Single(entries).Scope;
        Assert.Equal("north", scope["AcmeTenant"]);
        Assert.Equal("[1,2]", scope["AcmeLines"]);
        Assert.Equal(true, scope["AcmeUrgent"]);
        Assert.Equal("execution-1", scope["WorkflowInstanceId"]);
    }

    [Fact]
    public async Task A_level_the_host_has_off_writes_nothing_and_the_step_completes()
    {
        var entries = await RunAsync(
            log =>
            {
                log.Message = "Acme order received";
                log.Category = "Acme.Orders";
            },
            builder => builder.AddFilter("Acme.Orders", LogLevel.Warning));

        Assert.Empty(entries);
    }

    [Fact]
    public async Task Level_None_writes_nothing()
    {
        var entries = await RunAsync(log =>
        {
            log.Message = "Acme order received";
            log.Level = LogLevel.None;
        });

        Assert.Empty(entries);
    }

    [Fact]
    public async Task A_failing_destination_does_not_fail_the_step_and_is_reported_without_the_entry()
    {
        var provider = new CapturingProvider { FailCategory = "Acme.Orders" };

        var transition = await ExecuteAsync(provider, null, log =>
        {
            log.Message = "Acme secret order {OrderId}";
            log.Category = "Acme.Orders";
            log.Arguments = Json("""{ "OrderId": 42 }""");
        });

        Assert.IsNotAssignableFrom<IActivityFaultTransition>(transition);
        var report = Assert.Single(provider.Entries);
        Assert.Equal((LogLevel.Error, typeof(Log).FullName), (report.Level, report.Category));
        Assert.DoesNotContain("Acme", report.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("42", report.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failing_report_does_not_fail_the_step_either()
    {
        var provider = new CapturingProvider { FailCategory = null, FailAll = true };

        var transition = await ExecuteAsync(provider, null, log => log.Message = "Acme order received");

        Assert.IsNotAssignableFrom<IActivityFaultTransition>(transition);
        Assert.Empty(provider.Entries);
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static async Task<IReadOnlyList<Entry>> RunAsync(Action<Log> configure, Action<ILoggingBuilder>? logging = null)
    {
        var provider = new CapturingProvider();
        var transition = await ExecuteAsync(provider, logging, configure);
        Assert.IsNotAssignableFrom<IActivityFaultTransition>(transition);
        return provider.Entries;
    }

    private static async Task<ActivityTransition> ExecuteAsync(CapturingProvider provider, Action<ILoggingBuilder>? logging, Action<Log> configure)
    {
        using var factory = LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Trace);
            builder.AddProvider(provider);
            logging?.Invoke(builder);
        });
        var log = new Log(factory);
        configure(log);
        var context = new SimpleActivityExecutionContext(log, CancellationToken.None, workflowExecutionId: "execution-1",
            invocationId: "invocation-1", executableNodeId: "node-1");
        return await ((IActivity)log).ExecuteAsync(context.ToActivityExecutionContext());
    }

    private sealed record Entry(LogLevel Level, string Category, string Text, IReadOnlyDictionary<string, object?> Values, IReadOnlyDictionary<string, object?> Scope);

    private sealed class CapturingProvider : ILoggerProvider, ISupportExternalScope
    {
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

        public List<Entry> Entries { get; } = [];
        public string? FailCategory { get; init; }
        public bool FailAll { get; init; }

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);
        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;
        public void Dispose() { }

        private sealed class CapturingLogger(CapturingProvider owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => owner._scopes.Push(state);
            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (owner.FailAll || category == owner.FailCategory)
                    throw new IOException("The Acme log file is locked.");

                var scope = new Dictionary<string, object?>(StringComparer.Ordinal);
                owner._scopes.ForEachScope((item, target) =>
                {
                    if (item is IEnumerable<KeyValuePair<string, object?>> pairs)
                        foreach (var pair in pairs)
                            target[pair.Key] = pair.Value;
                }, scope);
                var values = state is IEnumerable<KeyValuePair<string, object?>> named
                    ? named.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
                    : [];
                owner.Entries.Add(new Entry(logLevel, category, formatter(state, exception), values, scope));
            }
        }
    }
}
