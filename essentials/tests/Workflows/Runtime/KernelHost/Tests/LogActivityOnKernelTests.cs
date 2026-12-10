using System.Text.Json.Nodes;
using Elsa.Activities.Primitives.Activities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// Spec 1254 on a kernel host: the <c>Log</c> activity writes one entry to the host's logging and never fails its
/// workflow. Each case runs Log the way a kernel host runs it, as an installed activity that gets its inputs as the
/// published JSON. The entries are read from a real logger factory, so the text is what Microsoft.Extensions.Logging
/// formats.
/// </summary>
public sealed class LogActivityOnKernelTests
{
    [Fact]
    public async Task A_message_alone_is_written_at_Information_in_category_Process()
    {
        var entries = await RunAsync(new JsonObject { ["message"] = "Acme order received" });

        var entry = Assert.Single(entries);
        Assert.Equal((LogLevel.Information, "Process", "Acme order received"), (entry.Level, entry.Category, entry.Text));
    }

    [Fact]
    public async Task Level_and_category_are_the_entry_s()
    {
        var entries = await RunAsync(new JsonObject { ["message"] = "Acme stock low", ["level"] = "Warning", ["category"] = "Acme.Orders" });

        var entry = Assert.Single(entries);
        Assert.Equal((LogLevel.Warning, "Acme.Orders"), (entry.Level, entry.Category));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task A_blank_category_is_Process(string? category)
    {
        var entries = await RunAsync(new JsonObject { ["category"] = category });

        Assert.Equal("Process", Assert.Single(entries).Category);
    }

    [Fact]
    public async Task A_missing_message_is_an_empty_message()
    {
        var entries = await RunAsync([]);

        Assert.Equal(string.Empty, Assert.Single(entries).Text);
    }

    [Fact]
    public async Task An_object_fills_the_placeholders_by_name()
    {
        var entries = await RunAsync(new JsonObject
        {
            ["message"] = "Acme order {OrderId} from {Customer}",
            ["arguments"] = Json("""{ "Customer": "acme", "OrderId": 42 }"""),
        });

        var entry = Assert.Single(entries);
        Assert.Equal("Acme order 42 from acme", entry.Text);
        Assert.Equal(42L, entry.Values["OrderId"]);
        Assert.Equal("acme", entry.Values["Customer"]);
    }

    [Fact]
    public async Task A_list_fills_the_placeholders_by_position()
    {
        var entries = await RunAsync(new JsonObject
        {
            ["message"] = "Acme order {OrderId} from {Customer}",
            ["arguments"] = Json("""[42, "acme", "ignored"]"""),
        });

        Assert.Equal("Acme order 42 from acme", Assert.Single(entries).Text);
    }

    [Fact]
    public async Task A_string_that_holds_a_JSON_object_is_that_object()
    {
        var entries = await RunAsync(new JsonObject { ["message"] = "Acme order {OrderId}", ["arguments"] = """{"OrderId":42}""" });

        Assert.Equal("Acme order 42", Assert.Single(entries).Text);
    }

    [Fact]
    public async Task Any_other_single_value_is_the_first_value()
    {
        var entries = await RunAsync(new JsonObject { ["message"] = "Acme order {OrderId}", ["arguments"] = "A-42" });

        Assert.Equal("Acme order A-42", Assert.Single(entries).Text);
    }

    [Fact]
    public async Task A_placeholder_without_a_value_is_null_and_the_step_completes()
    {
        var entries = await RunAsync(new JsonObject
        {
            ["message"] = "Acme order {OrderId} from {Customer}",
            ["arguments"] = Json("""{ "OrderId": 42 }"""),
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
        // A JSON null reaches the activity as no value, so on a kernel host the "null" row takes the same path as the
        // row without arguments.
        var inputs = new JsonObject { ["message"] = message };
        if (arguments is not null)
            inputs["arguments"] = Json(arguments);

        var entries = await RunAsync(inputs);

        Assert.Equal(message, Assert.Single(entries).Text);
    }

    [Fact]
    public async Task Format_alignment_escaped_braces_and_capture_hints_are_read_as_the_logger_reads_them()
    {
        var entries = await RunAsync(new JsonObject
        {
            ["message"] = "{{Acme}} {@Order} costs {Total:0.00} for {Customer,6}",
            ["arguments"] = Json("""{ "Order": { "id": 42 }, "Total": 12.5, "Customer": "acme" }"""),
        });

        Assert.Equal("""{Acme} {"id":42} costs 12.50 for   acme""", Assert.Single(entries).Text);
    }

    [Fact]
    public async Task A_message_without_placeholders_is_written_as_it_is_also_with_arguments()
    {
        var entries = await RunAsync(new JsonObject { ["message"] = "Use {{braces}} for Acme", ["arguments"] = Json("""{ "OrderId": 42 }""") });

        Assert.Equal("Use {{braces}} for Acme", Assert.Single(entries).Text);
    }

    [Fact]
    public async Task An_object_value_keeps_its_own_characters()
    {
        var entries = await RunAsync(new JsonObject
        {
            ["message"] = "Acme customer {Customer}",
            ["arguments"] = Json("""{ "Customer": { "name": "Zoë <north>" } }"""),
        });

        Assert.Equal("""Acme customer {"name":"Zoë <north>"}""", Assert.Single(entries).Text);
    }

    [Theory]
    [InlineData("""Acme payload {"id":{OrderId}}""")]
    [InlineData("Acme {OrderId} }")]
    public async Task A_template_the_logger_rejects_loses_the_entry_reports_it_and_completes(string message)
    {
        var provider = new LogEntries();

        var transition = await ExecuteAsync(provider, null, new JsonObject { ["message"] = message, ["arguments"] = Json("""{ "OrderId": 42 }""") });

        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
        var report = Assert.Single(provider.All);
        Assert.Equal((LogLevel.Error, typeof(Log).FullName), (report.Level, report.Category));
        Assert.DoesNotContain("Acme", report.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Attributes_and_the_workflow_instance_id_are_the_entry_s_scope()
    {
        var entries = await RunAsync(new JsonObject
        {
            ["message"] = "Acme order received",
            ["attributes"] = new JsonObject
            {
                ["AcmeTenant"] = "north",
                ["AcmeLines"] = Json("[1,2]"),
                ["AcmeUrgent"] = true,
                ["WorkflowInstanceId"] = "the author's own",
            },
        });

        var scope = Assert.Single(entries).Scope;
        Assert.Equal("north", scope["AcmeTenant"]);
        Assert.Equal("[1,2]", scope["AcmeLines"]);
        Assert.Equal(true, scope["AcmeUrgent"]);
        Assert.Equal(Instance, scope[Log.WorkflowInstanceIdAttribute]);
    }

    [Fact]
    public async Task A_level_the_host_has_off_writes_nothing_and_the_step_completes()
    {
        var entries = await RunAsync(
            new JsonObject { ["message"] = "Acme order received", ["category"] = "Acme.Orders" },
            logging => logging.AddFilter("Acme.Orders", LogLevel.Warning));

        Assert.Empty(entries);
    }

    [Fact]
    public async Task Level_None_writes_nothing()
    {
        var entries = await RunAsync(new JsonObject { ["message"] = "Acme order received", ["level"] = "None" });

        Assert.Empty(entries);
    }

    [Fact]
    public async Task A_failing_destination_does_not_fail_the_step_and_is_reported_without_the_entry()
    {
        var provider = new LogEntries { FailCategory = "Acme.Orders" };

        var transition = await ExecuteAsync(provider, null, new JsonObject
        {
            ["message"] = "Acme secret order {OrderId}",
            ["category"] = "Acme.Orders",
            ["arguments"] = Json("""{ "OrderId": 42 }"""),
            ["attributes"] = new JsonObject { ["AcmeTenant"] = "north" },
        });

        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
        var report = Assert.Single(provider.All);
        Assert.Equal((LogLevel.Error, typeof(Log).FullName), (report.Level, report.Category));
        Assert.DoesNotContain("Acme", report.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("42", report.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("AcmeTenant", report.Scope.Keys);
    }

    [Fact]
    public async Task A_failing_report_does_not_fail_the_step_either()
    {
        var provider = new LogEntries { FailAll = true };

        var transition = await ExecuteAsync(provider, null, new JsonObject { ["message"] = "Acme order received" });

        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
        Assert.Empty(provider.All);
    }

    private const string Instance = "instance-1";

    private static JsonNode? Json(string json) => JsonNode.Parse(json);

    private static async Task<IReadOnlyCollection<LogEntries.Entry>> RunAsync(JsonObject inputs, Action<ILoggingBuilder>? logging = null)
    {
        var provider = new LogEntries();
        var transition = await ExecuteAsync(provider, logging, inputs);
        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
        return provider.All;
    }

    private static async Task<Native.Transition> ExecuteAsync(LogEntries provider, Action<ILoggingBuilder>? logging, JsonObject inputs)
    {
        await using var services = LogEntries.Services(provider, logging);
        var call = new Native.NativeHostedCall(LogEntries.LogKey, inputs, Instance, "frame-1", "log", 0, "effect-1");
        var transition = await LogEntries.Runner().RunAsync(services, call, CancellationToken.None);
        // Whatever happens to the entry, the step completes with its one outcome.
        Assert.Equal((Native.TransitionKind.Complete, "Done"), (transition.Kind, transition.Outcome));
        return transition;
    }
}

/// <summary>A logging provider that keeps what a Log step writes, and can fail the way a locked destination does.</summary>
internal sealed class LogEntries : ILoggerProvider, ISupportExternalScope
{
    public const string LogKey = "Elsa.Activities.Primitives.Activities.Log";

    private readonly System.Collections.Concurrent.ConcurrentQueue<Entry> _entries = new();
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

    public IReadOnlyCollection<Entry> All => _entries;
    public string? FailCategory { get; init; }
    public bool FailAll { get; init; }

    /// <summary>The runner of a kernel host whose registry holds Log under its type key.</summary>
    public static InstalledActivities Runner() => new(new InstalledActivityTests.Registry((LogKey, typeof(Log))));

    public static ServiceProvider Services(LogEntries entries, Action<ILoggingBuilder>? logging = null) =>
        new ServiceCollection().AddLogging(builder =>
        {
            builder.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddProvider(entries);
            logging?.Invoke(builder);
        }).BuildServiceProvider();

    public ILogger CreateLogger(string categoryName) => new Capturing(this, categoryName);
    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;
    public void Dispose() { }

    public sealed record Entry(LogLevel Level, string Category, string Text, IReadOnlyDictionary<string, object?> Values, IReadOnlyDictionary<string, object?> Scope);

    private sealed class Capturing(LogEntries owner, string category) : ILogger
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
            owner._entries.Enqueue(new Entry(logLevel, category, formatter(state, exception), values, scope));
        }
    }
}
