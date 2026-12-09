using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Primitives.Activities;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// Log (spec 1254) on a kernel host. The kernel catalog does not refuse it, and the host runs the one .NET Log activity
/// as an installed activity, which writes to the host's logging.
/// </summary>
public sealed class LogOnKernelTests
{
    private const string LogKey = "Elsa.Activities.Primitives.Activities.Log";

    [Fact]
    public void The_kernel_catalog_leaves_Log_to_the_host()
    {
        Assert.Equal(LogKey, typeof(Log).FullName);
        Assert.DoesNotContain(LogKey, Native.NativeActivityCatalog.Unsupported);
        Assert.DoesNotContain(LogKey, Native.NativeActivityCatalog.Supported.Keys);
        Assert.False(Native.NativeActivityCatalog.IsBuiltIn(LogKey));
    }

    [Fact]
    public async Task Log_writes_its_entry_to_the_host_s_logging()
    {
        var entries = new Captured();
        var call = new Native.NativeHostedCall(LogKey, new JsonObject
        {
            ["message"] = "Acme order {OrderId} failed",
            // Publishing keeps the authored value, so the level arrives as the name Studio offers.
            ["level"] = "Error",
            ["category"] = "Acme.Orders",
            ["arguments"] = new JsonObject { ["OrderId"] = 42 },
            ["attributes"] = new JsonObject { ["AcmeTenant"] = "north" },
        }, "instance-1", "frame-1", "log", 0, "effect-1");

        var transition = await Runner().RunAsync(Services(entries), call, CancellationToken.None);

        Assert.Equal(Native.TransitionKind.Complete, transition.Kind);
        var entry = Assert.Single(entries.All);
        Assert.Equal((LogLevel.Error, "Acme.Orders", "Acme order 42 failed"), (entry.Level, entry.Category, entry.Text));
        Assert.Equal("north", entry.Scope["AcmeTenant"]);
        Assert.Equal("instance-1", entry.Scope[Log.WorkflowInstanceIdAttribute]);
    }

    [Fact]
    public async Task A_mapped_workflow_runs_its_Log_step_and_goes_on()
    {
        var message = new ActivityInputContract("message", "Message", new ValueTypeDescriptor("String"), false, true, false, null, ActivityValuePolicy.Default);
        var root = Sequence("root",
            InstalledActivityTests.Installed("log", Literal("message", "Acme order shipped", "String"), alias: LogKey, outcomes: ["Done"], extraInputs: [message]),
            SetOutput("after", "after", Literal("value", "went on", "String")));
        var workflow = NativeExecutableMapper.Map(Executable(root));
        var entries = new Captured();

        var turn = await NativeTurn.StartAsync(workflow, new Native.NativeExecutionOptions { HostedActivities = new Hook(Runner(), Services(entries)) });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("went on", turn.Output!["after"]!.GetValue<string>());
        var entry = Assert.Single(entries.All);
        Assert.Equal((LogLevel.Information, Log.DefaultCategory, "Acme order shipped"), (entry.Level, entry.Category, entry.Text));
    }

    private static InstalledActivities Runner() => new(new InstalledActivityTests.Registry((LogKey, typeof(Log))));

    private static IServiceProvider Services(Captured entries) =>
        new ServiceCollection().AddLogging(logging => logging.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddProvider(entries)).BuildServiceProvider();

    private sealed class Hook(InstalledActivities runner, IServiceProvider services) : Native.INativeHostedActivities
    {
        public ValueTask<Native.Transition> ExecuteAsync(Native.NativeHostedCall call, CancellationToken cancellationToken) =>
            runner.RunAsync(services, call, cancellationToken);
    }

    private sealed record Entry(LogLevel Level, string Category, string Text, IReadOnlyDictionary<string, object?> Scope);

    private sealed class Captured : ILoggerProvider, ISupportExternalScope
    {
        private readonly ConcurrentQueue<Entry> _entries = new();
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

        public IReadOnlyCollection<Entry> All => _entries;

        public ILogger CreateLogger(string categoryName) => new Capturing(this, categoryName);
        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;
        public void Dispose() { }

        private sealed class Capturing(Captured owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => owner._scopes.Push(state);
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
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
