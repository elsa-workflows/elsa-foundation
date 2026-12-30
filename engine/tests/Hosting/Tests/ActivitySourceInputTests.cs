using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Values;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using Activities = Elsa.Activities;
using Contract = Elsa.Actors.Core;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>An activity from a source gets its inputs by the rules of a class: each rule runs against both, with one descriptor.</summary>
public sealed class ActivitySourceInputTests
{
    private const string Key = "Tests.EveryInput";

    [Theory]
    [InlineData("""{ "Text": "a", "Count": 3, "Price": 1.25, "Flag": true, "When": "2026-12-29", "Items": ["x"], "Any": { "a": [1] } }""", null)]
    [InlineData("""{ "Flag": "true" }""", "hosted.input-invalid")]
    [InlineData("""{ "Note": null, "Any": null, "Price": null }""", null)]
    [InlineData("""{ "Text": null }""", Native.NullInputCodes.Refused)]
    [InlineData("""{ "Count": null }""", Native.NullInputCodes.Refused)]
    [InlineData("""{ "Count": "many" }""", "hosted.input-invalid")]
    [InlineData("""{ "Items": 4 }""", "hosted.input-invalid")]
    [InlineData("""{ "Removed": 1 }""", "hosted.input-unknown")]
    public async Task A_value_is_read_refused_and_reported_as_for_a_class(string inputs, string? refusal)
    {
        foreach (var defaultOnNull in new[] { false, true })
        {
            var (expected, expectedWarnings) = await RunAsync(OfClass(), inputs, defaultOnNull);
            var (actual, warnings) = await RunAsync(OfSource(), inputs, defaultOnNull);

            if (!defaultOnNull) Assert.Equal(refusal, expected.Fault?.Code);
            Assert.Equal(expected.Kind, actual.Kind);
            Assert.Equal(expected.Result?.ToJsonString(), actual.Result?.ToJsonString());
            Assert.Equal(expected.Fault?.Code, actual.Fault?.Code);
            Assert.Equal(expected.Fault?.Message.Replace(nameof(EveryInput), Key, StringComparison.Ordinal), actual.Fault?.Message);
            Assert.Equal(expectedWarnings, warnings);
        }
    }

    [Fact]
    public void A_null_for_a_required_input_is_refused_before_the_run_starts_as_for_a_class()
    {
        foreach (var defaultOnNull in new[] { false, true })
        {
            var expected = RegisteredLeafInvocation.RequiredNullRefusals(OfClass(), defaultOnNull);
            var actual = RegisteredLeafInvocation.RequiredNullRefusals(OfSource(), defaultOnNull);

            Assert.Equal(["Text"], actual.Keys);
            Assert.Equal(expected.Keys, actual.Keys);
        }
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, WorkflowConnectionAdmission.NotAdmittedCode)]
    public async Task A_connection_is_given_or_refused_as_for_a_class(bool appliesConnections, string? refusal)
    {
        const string inputs = """{ "Partner": { "connection": "crm", "type": "http" } }""";

        var (expected, _) = await RunAsync(OfClass(), inputs, appliesConnections: appliesConnections);
        var (actual, _) = await RunAsync(OfSource(), inputs, appliesConnections: appliesConnections);

        Assert.Equal(refusal, actual.Fault?.Code);
        Assert.Equal(expected.Fault?.Code, actual.Fault?.Code);
        Assert.Equal(expected.Result?.ToJsonString(), actual.Result?.ToJsonString());
    }

    [Fact]
    public async Task A_secret_is_resolved_for_the_call_and_masked_in_a_fault_as_for_a_class()
    {
        foreach (var registration in new[] { OfClass(), OfSource() })
        {
            var (given, _) = await RunAsync(registration, "{}", secret: "ApiKey");
            var (thrown, _) = await RunAsync(registration, """{ "Text": "throw" }""", secret: "ApiKey");
            var (refused, _) = await RunAsync(registration, "{}", secret: "Text");

            Assert.Equal("hunter2", given.Result?["ApiKey"]?.GetValue<string>());
            Assert.Equal("exception", thrown.Fault?.Code);
            Assert.Contains("Rejected [secret:partner-key].", thrown.Fault!.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("hunter2", thrown.Fault.Message, StringComparison.Ordinal);
            Assert.Equal("hosted.input-unknown", refused.Fault?.Code);
        }
    }

    [Fact]
    public async Task A_secret_in_an_error_of_the_factory_is_masked()
    {
        var registration = new Activities.ActivityRegistration(Descriptor, (_, inputs) =>
            throw new InvalidOperationException($"No client for {inputs.Get<string>("ApiKey")}."));

        var (thrown, _) = await RunAsync(registration, "{}", secret: "ApiKey");

        Assert.Contains("No client for [secret:partner-key].", thrown.Fault!.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", thrown.Fault.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_activity_that_a_source_created_is_disposed_after_its_call()
    {
        var activity = new Disposable();

        var (transition, _) = await RunAsync(new(Descriptor, (_, _) => activity), "{}");

        Assert.Equal("Done", transition.Outcome);
        Assert.True(activity.IsDisposed);
    }

    [Fact]
    public async Task A_waiting_activity_gets_the_inputs_of_its_first_call_again_when_it_resumes()
    {
        const string type = "Tests.AwaitReply";
        var descriptor = Describe(type, Activities.ActivityKind.Waiting, [new("Question", "String", true)]) with { Result = new("String") };
        var registry = new EngineActivityRegistry(
            [new Activities.ActivityRegistration(descriptor, (_, inputs) => new AwaitReply(inputs.Get<string>("Question")!), keyPrefix: "reply")], []);
        var collection = new ServiceCollection().AddSingleton<Activities.IActivityRegistry>(registry);
        Activities.ActivityServiceCollectionExtensions.AddActivityKeys(collection, "reply");
        using var services = collection.BuildServiceProvider();
        var invoker = new RegisteredLeafInvocation();
        var asked = Asking("How many?");

        var waiting = await NativeTurn.StartAsync(Model(asked), asked);
        var (key, wait) = Assert.Single(waiting.Subscribed);
        // The published value differs by now, as it can when a variable changed while the activity waited.
        var completed = await waiting.DeliverAsync(Model(Asking("Why?")),
            new Contract.Message("answer", Contract.Kinds.Event, "\"three\"", Event: new(key, "answer", wait)));

        Assert.Equal(Contract.ActorStatus.Finished, completed.Status);
        Assert.Equal("How many? three", completed.Native.Results["ask"]?.GetValue<string>());

        Native.Workflow Asking(string question) => NativeExecutableMapper.Map(
            Executable(Node("ask", type, [Literal("Question", question, "String")], descriptorType: Activities.ActivityRegistry.CatalogConsumer)),
            EngineHostCapabilities.All, definition: null, activityRegistry: registry);

        Native.NativeExecutionModel Model(Native.Workflow workflow) => new(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(services, call, token)
        });
    }

    private static async Task<(Native.Transition Transition, List<string> Warnings)> RunAsync(Activities.ActivityRegistration registration, string inputs,
        bool defaultOnNull = false, bool appliesConnections = true, string? secret = null)
    {
        using var services = new ServiceCollection().AddSingleton<IRuntimeSecretResolver, PartnerKey>()
            .AddScoped<IRuntimeSecretMask, DefaultRuntimeSecretMask>().BuildServiceProvider();
        using var scope = services.CreateScope();
        var warnings = new List<string>();
        var call = new Native.NativeHostedCall(Key, JsonNode.Parse(inputs)!.AsObject(), "run", "frame", "node", 1, "effect")
        {
            PinnedVersion = "1.0.0",
            ActivationRegistration = registration,
            DefaultOnNull = defaultOnNull,
            Warn = warning => warnings.Add(warning.Code),
            Secrets = secret is null ? new Dictionary<string, Native.NativeSecretReference>()
                : new Dictionary<string, Native.NativeSecretReference> { [secret] = new("partner-key") }
        };
        var transition = await new RegisteredLeafInvocation().RunAsync(scope.ServiceProvider, call, default,
            appliesConnections: appliesConnections, secretTenant: "tenant");
        return (transition, warnings);
    }

    private static Activities.ActivityRegistration OfClass() => new(typeof(EveryInput), Descriptor, _ => new EveryInput());

    private static Activities.ActivityRegistration OfSource() => new(Descriptor, (_, inputs) => new EveryInput
    {
        Text = inputs.Get<string>("Text") ?? "",
        Note = inputs.Get<string>("Note"),
        Count = inputs.Get<int?>("Count") ?? 0,
        Price = inputs.Get<decimal?>("Price"),
        Flag = inputs.Get<bool?>("Flag") ?? false,
        When = inputs.Get<DateOnly?>("When") ?? default,
        Items = inputs.Get<List<string>>("Items") ?? [],
        Any = inputs.Get<JsonElement?>("Any"),
        Partner = inputs.Get<Activities.ConnectionReference>("Partner"),
        ApiKey = inputs.Get<string>("ApiKey")
    });

    private static Activities.ActivityDescriptor Descriptor { get; } = Describe(Key, Activities.ActivityKind.Leaf,
    [
        new("Text", "String", true), new("Note", "String", false) { IsNullable = true }, new("Count", "Int32", false),
        new("Price", "Decimal?", false), new("Flag", "Boolean", false), new("When", "DateOnly", false),
        new("Items", "String", false) { CollectionKind = "List" }, new("Any", "Any", false) { IsNullable = true },
        new("Partner", TypeAliasConvention.CanonicalAlias(typeof(Activities.ConnectionReference)), false, ConnectionType: "http") { IsNullable = true },
        new("ApiKey", "String", false, IsSensitive: true, IsCredential: true) { IsNullable = true }
    ]);

    private static Activities.ActivityDescriptor Describe(string type, Activities.ActivityKind kind, IReadOnlyList<Activities.ActivityInputDescriptor> inputs) =>
        new(type, "1.0.0", kind, inputs, [], ["Done"], [], null, false, Activities.SideEffectProfile.External, false, false, null, new(type));

    private sealed class PartnerKey : IRuntimeSecretResolver
    {
        public ValueTask<RuntimeSecretResolution> ResolveAsync(RuntimeSecretResolutionRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(RuntimeSecretResolution.Success("hunter2"));
    }

    private sealed class EveryInput : Activities.IActivity
    {
        public string Text { get; set; } = "";
        public string? Note { get; set; }
        public int Count { get; set; }
        public decimal? Price { get; set; }
        public bool Flag { get; set; }
        public DateOnly When { get; set; }
        public List<string> Items { get; set; } = [];
        public JsonElement? Any { get; set; }
        [Activities.ActivityConnection(ConnectionType = "http")]
        public Activities.ConnectionReference? Partner { get; set; }
        [Activities.ActivityInput(IsCredential = true)]
        public string? ApiKey { get; set; }

        public ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) => Text == "throw"
            ? throw new InvalidOperationException($"Rejected {ApiKey}.")
            : ValueTask.FromResult(new Activities.ActivityTransition(Activities.ActivityTransitionKind.Complete, JsonSerializer.SerializeToElement(this), "Done"));
    }

    private sealed class Disposable : Activities.IActivity, IDisposable
    {
        public bool IsDisposed { get; private set; }

        public void Dispose() => IsDisposed = true;

        public ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) =>
            ValueTask.FromResult(new Activities.ActivityTransition(Activities.ActivityTransitionKind.Complete, null, IsDisposed ? "Disposed" : "Done"));
    }

    private sealed class AwaitReply(string question) : Activities.StatefulActivity<string, int, string>
    {
        protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context, string? start) =>
            new(Suspend(0, Activities.Wait.On("reply:first")));

        protected override ValueTask<Activities.ActivityTransition> ResumeAsync(Activities.ActivityExecutionContext context, int state, string? payload) =>
            new(Complete($"{question} {payload}"));
    }
}
