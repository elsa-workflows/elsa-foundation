extern alias ActivityKit;

using System.Text.Json;
using Elsa.Activities.Primitives;
using Elsa.Activities.Primitives.Activities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using Contract = global::Elsa.Activities;
using Kit = ActivityKit::Elsa.Activities.Testing;

namespace Elsa.Activities.Runtime.Tests;

public sealed class PrimitiveLeafConformanceTests
{
    private static readonly Contract.ActivityExecutionContext Context = new("run", "leaf", "-", 0, "effect");

    [Fact]
    public Task Break_replays_its_named_outcome() => Check<Break>(null, result =>
    {
        AssertUnit(result);
        Assert.Equal("Break", result.Outcome);
    });

    [Theory]
    [InlineData(null, null, "workflow.fault", "The workflow faulted.")]
    [InlineData(" rejected ", " Order rejected ", "rejected", "Order rejected")]
    public Task Fault_replays_its_diagnosis(string? code, string? message, string expectedCode, string expectedMessage) =>
        Check<Fault>(activity =>
        {
            activity.Code = code;
            activity.Message = message;
            activity.Category = "business";
        }, result =>
        {
            Assert.Equal(Contract.ActivityTransitionKind.Fault, result.Kind);
            Assert.Equal(new Contract.ActivityFault(expectedCode, expectedMessage, category: "business") { IsFinal = true }, result.Fault);
            Assert.Null(result.Result);
            Assert.Null(result.Effects);
        });

    [Theory]
    [InlineData("null")]
    [InlineData("""{"size":12,"ready":true}""")]
    public async Task Inline_replays_the_materialized_value(string json)
    {
        using var document = JsonDocument.Parse(json);
        await Check<Inline>(activity => activity.Expression = document.RootElement.Clone(), result =>
        {
            Assert.Equal(Contract.ActivityTransitionKind.Complete, result.Kind);
            Assert.True(JsonElement.DeepEquals(document.RootElement, result.Result!.Value));
            Assert.Null(result.Effects);
        });
    }

    [Fact]
    public async Task Log_replays_the_entry_to_a_local_logger()
    {
        using var logger = new RecordingLogger();
        await Check<Log>(activity =>
        {
            activity.Category = "Orders";
            activity.Message = "Ready";
            activity.Level = LogLevel.Warning;
        }, AssertUnit, services => services.AddSingleton<ILoggerFactory>(logger));

        Assert.Equal(new[] { ("Orders", LogLevel.Warning, "Ready"), ("Orders", LogLevel.Warning, "Ready") }, logger.Entries);
    }

    [Fact]
    public Task WriteLine_replays_its_unit_completion() =>
        Check<WriteLine>(activity => activity.Text = "Conformance line", AssertUnit);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task WriteLines_replays_its_unit_completion(bool hasLines) =>
        Check<WriteLines>(activity => activity.Lines = hasLines ? ["First conformance line", "Second conformance line"] : [], AssertUnit);

    [Theory]
    [InlineData(false, null, "event:Signed")]
    [InlineData(true, "order-7", "event-correlation:")]
    [InlineData(false, " order-7 ", "event-correlation:")]
    public Task PublishEvent_replays_the_key_payload_and_delivery_scope(bool local, string? correlation, string keyPrefix)
    {
        var payload = JsonSerializer.SerializeToElement(new { approved = true });
        return Check<PublishEvent>(activity =>
        {
            activity.EventName = "Signed";
            activity.CorrelationId = correlation;
            activity.Payload = payload;
            activity.IsLocalEvent = local;
        }, result =>
        {
            Assert.Equal(Contract.ActivityTransitionKind.Complete, result.Kind);
            Assert.Equal("Done", result.Outcome);
            var publication = Assert.IsType<Contract.Effect.Publication>(Assert.Single(result.Effects!));
            if (correlation is null)
                Assert.Equal(keyPrefix, publication.Key);
            else
                Assert.StartsWith(keyPrefix, publication.Key);
            Assert.Equal(local, publication.LocalOnly);
            Assert.Equal(correlation is null || local ? null : new Contract.Effect.Publication.CorrelatedStart("event:Signed", "order-7"), publication.Starts);
            Assert.True(JsonElement.DeepEquals(payload, publication.Payload!.Value));
        });
    }

    private static void AssertUnit(Contract.ActivityTransition result)
    {
        Assert.Equal(Contract.ActivityTransitionKind.Complete, result.Kind);
        Assert.Equal("{}", result.Result!.Value.GetRawText());
        Assert.Null(result.Effects);
        Assert.Null(result.Waits);
    }

    private static async Task Check<T>(Action<T>? bind, Action<Contract.ActivityTransition> verify,
        Action<IServiceCollection>? configure = null) where T : class, Contract.IActivity
    {
        var services = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        configure?.Invoke(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetServices<Contract.ActivityRegistration>(), item => item.ImplementationType == typeof(T));
        await Kit.ActivityConformance.Check(new Kit.ActivityScenario<T>(
            () => (T)registration.Create(scope.ServiceProvider),
            async run => verify(await run.ExecuteAsync(Context)),
            (activity, _) => bind?.Invoke(activity)));
    }

    private sealed class RecordingLogger : ILoggerFactory
    {
        public List<(string Category, LogLevel Level, string Message)> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, Entries);
        public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();
        public void Dispose() { }

        private sealed class Logger(string category, List<(string, LogLevel, string)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => entries.Add((category, logLevel, formatter(state, exception)));
        }
    }
}
