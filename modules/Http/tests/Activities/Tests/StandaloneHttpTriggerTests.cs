using System.Text;
using System.Text.Json;
using Elsa.Activities.Http.Receiving;
using Elsa.Activities.Http.Routing;
using Elsa.Activities.Http.Responding;
using Elsa.Activities.Http.StandaloneTriggers;
using Elsa.Http.Content;
using Elsa.Http.Core.Routing;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Elsa.Activities.Http.Tests;

public sealed class StandaloneHttpTriggerTests
{
    [Fact]
    public async Task Async_partial_receipt_uses_real_accepted_capture_and_does_not_disclose_target_names()
    {
        using var fixture = new Fixture(partial: true);
        await fixture.InvokeAsync();
        var json = fixture.Response();
        Assert.Equal(202, fixture.Http.Response.StatusCode);
        Assert.Equal("PartiallyAccepted", json.GetProperty("admission").GetString());
        Assert.Equal("AcceptAvailable", json.GetProperty("admissionPolicy").GetString());
        Assert.Equal(1, json.GetProperty("acceptedCount").GetInt32());
        Assert.Equal(1, json.GetProperty("refusedCount").GetInt32());
        Assert.DoesNotContain("private-definition", json.GetRawText());
        Assert.DoesNotContain("private-subscription", json.GetRawText());
        Assert.Equal("18446744073709551615", fixture.Port.Signal!.Payload.GetProperty("amount").GetRawText());
        Assert.False(fixture.Port.Signal.Metadata.TryGetProperty("reservation", out _));
        Assert.Equal([RuntimeIngressTransportState.AwaitingResponse, RuntimeIngressTransportState.WriteCompleted], fixture.Observer.Items.Select(item => item.State));
    }

    [Theory]
    [InlineData(false, 503)]
    [InlineData(true, 400)]
    public async Task Zero_or_require_all_refusal_never_acknowledges_acceptance(bool invalidInput, int expectedStatus)
    {
        using var fixture = new Fixture();
        fixture.Port.Refusal = new("all-subscribers-required", [new("private-subscription-b", 1,
            invalidInput ? "Input" : "Admission", invalidInput ? "IncompatibleValue" : "target-unavailable")], ["private-subscription-a"]);
        await fixture.InvokeAsync();
        Assert.Equal(expectedStatus, fixture.Http.Response.StatusCode);
        Assert.Equal(0, fixture.Response().GetProperty("acceptedCount").GetInt32());
        Assert.Contains(fixture.Response().GetProperty("recipients").EnumerateArray(), item => item.GetProperty("admission").GetString() == "NotAcceptedDueToPolicy");
        Assert.Empty(fixture.Observer.Items);
    }

    [Theory]
    [InlineData("{invalid", 1024, 400)]
    [InlineData("{\"amount\":12345}", 2, 413)]
    public async Task Invalid_or_oversized_body_has_no_admission_effect(string body, int maximum, int expected)
    {
        using var fixture = new Fixture(body: body, maxBytes: maximum);
        await fixture.InvokeAsync();
        Assert.Equal(expected, fixture.Http.Response.StatusCode);
        Assert.Equal(0, fixture.Port.Calls);
        Assert.Empty(fixture.Observer.Items);
    }

    [Theory]
    // A standalone trigger delivers the parsed body only: an upload has none, and a malformed one is no 413 (spec 1247 D5).
    [InlineData("upload")]
    [InlineData("empty")]
    [InlineData("malformed")]
    public async Task Multipart_body_is_refused_with_400_and_has_no_admission_effect(string kind)
    {
        const string crlf = "\r\n";
        var body = kind switch
        {
            "upload" => "--x" + crlf + "Content-Disposition: form-data; name=\"f\"; filename=\"a.txt\"" + crlf + crlf + "A" + crlf + "--x--" + crlf,
            "empty" => "--x--" + crlf,
            _ => "--x" + crlf + "not a part"
        };
        using var fixture = new Fixture();
        fixture.Http.Request.ContentType = "multipart/form-data; boundary=x";
        fixture.Http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        await fixture.InvokeAsync();
        Assert.Equal(400, fixture.Http.Response.StatusCode);
        Assert.Equal(0, fixture.Port.Calls);
        Assert.Empty(fixture.Observer.Items);
    }

    [Theory]
    [InlineData("application/json", "\"caf\u00e9\"")]
    [InlineData("text/plain", "caf\u00e9")]
    [InlineData("application/x-www-form-urlencoded", "name=caf\u00e9")]
    public async Task A_body_that_is_not_utf8_is_refused_with_400_and_has_no_admission_effect(string contentType, string body)
    {
        using var fixture = new Fixture();
        fixture.Http.Request.ContentType = contentType;
        fixture.Http.Request.Body = new MemoryStream(Encoding.Latin1.GetBytes(body));
        await fixture.InvokeAsync();
        Assert.Equal(400, fixture.Http.Response.StatusCode);
        Assert.Equal(0, fixture.Port.Calls);
        Assert.Empty(fixture.Observer.Items);
    }

    [Fact]
    public async Task Source_authentication_precedes_disclosure_of_ambiguous_reservations()
    {
        using var fixture = new Fixture();
        fixture.Reader.Rows = [fixture.Reservation with { Metadata = new Dictionary<string, string>(fixture.Reservation.Metadata)
            { [HttpEndpointRouting.AuthorizeMetadataKey] = bool.TrueString } }, fixture.Reservation with { OwnerId = "other-private-owner" }];
        await fixture.InvokeAsync();
        Assert.Equal(401, fixture.Http.Response.StatusCode);
        Assert.Equal(0, fixture.Port.Calls);
        Assert.Equal(0, fixture.Http.Response.Body.Length);
    }

    [Fact]
    public async Task Retained_replay_uses_captured_mode_after_current_resource_mode_changes()
    {
        using var fixture = new Fixture();
        fixture.Reader.Rows = [fixture.Reservation with { OwnerRevision = 2, Metadata = new Dictionary<string, string>(fixture.Reservation.Metadata)
            { ["http:standaloneMode"] = "WorkflowResponse", ["http:triggerState"] = "Paused" } }];
        fixture.Port.Replayed = true;
        await fixture.InvokeAsync();
        Assert.Equal(202, fixture.Http.Response.StatusCode);
        Assert.True(fixture.Response().GetProperty("replayed").GetBoolean());
        Assert.Equal("AsyncFanOut", fixture.CapturedMode);
        Assert.Equal(1, fixture.Port.Calls);
    }

    [Fact]
    public async Task Workflow_response_observes_an_instruction_from_a_fresh_scope_without_passing_the_exchange_to_a_workflow()
    {
        using var fixture = new Fixture(mode: "WorkflowResponse");
        fixture.RetainedResponse = new(RuntimeStandaloneHttpResponseState.Ready, "actor-response", 201, "text/plain",
            JsonSerializer.SerializeToElement("peer-response"), new Dictionary<string, string>());
        await fixture.InvokeAsync();
        Assert.Equal(201, fixture.Http.Response.StatusCode);
        Assert.Equal("peer-response", Encoding.UTF8.GetString(((MemoryStream)fixture.Http.Response.Body).ToArray()));
        Assert.Equal(RuntimeIngressTransportState.WriteCompleted, fixture.Observer.Items.Last().State);
    }

    [Fact]
    public async Task Ready_replay_returns_the_committed_response_without_prompting_the_processor()
    {
        using var fixture = new Fixture(mode: "WorkflowResponse", withProcessor: true);
        fixture.Port.Replayed = true;
        fixture.RetainedResponse = Reply();
        fixture.Processor.OnProcess = () => throw new InvalidOperationException("The processor is blocked by another writer.");

        await fixture.InvokeAsync();

        Assert.Equal(201, fixture.Http.Response.StatusCode);
        Assert.Equal("committed-response", Encoding.UTF8.GetString(((MemoryStream)fixture.Http.Response.Body).ToArray()));
        Assert.Equal("actor-response", fixture.Http.Response.Headers[HttpWorkflowResponse.WorkflowInstanceIdHeader].ToString());
        Assert.Equal(0, fixture.Processor.Calls);
        Assert.Equal([RuntimeIngressTransportState.AwaitingResponse, RuntimeIngressTransportState.WriteCompleted], fixture.Observer.Items.Select(item => item.State));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fresh_and_unresolved_responses_still_prompt_for_delivery(bool replayed)
    {
        using var fixture = new Fixture(mode: "WorkflowResponse", withProcessor: true);
        fixture.Port.Replayed = replayed;
        fixture.RetainedResponse = replayed
            ? new(RuntimeStandaloneHttpResponseState.Pending)
            : Reply();
        fixture.Processor.OnProcess = () => fixture.RetainedResponse = Reply();

        await fixture.InvokeAsync();

        Assert.Equal(201, fixture.Http.Response.StatusCode);
        Assert.Equal(1, fixture.Processor.Calls);
        Assert.Equal("committed-response", Encoding.UTF8.GetString(((MemoryStream)fixture.Http.Response.Body).ToArray()));
    }

    private static RuntimeStandaloneHttpResponse Reply() => new(RuntimeStandaloneHttpResponseState.Ready, "actor-response", 201, "text/plain",
        JsonSerializer.SerializeToElement("committed-response"), new Dictionary<string, string>());

    [Fact]
    public async Task Workflow_response_deadline_is_504_and_does_not_reverse_durable_admission()
    {
        using var fixture = new Fixture(mode: "WorkflowResponse", timeout: TimeSpan.FromMilliseconds(50));
        await fixture.InvokeAsync();
        Assert.Equal(504, fixture.Http.Response.StatusCode);
        Assert.Equal(fixture.Receipt.Item.OutboxItemId, fixture.Response().GetProperty("deliveryId").GetString());
        Assert.Equal(1, fixture.Port.Calls);
        Assert.Equal(RuntimeIngressTransportState.TimedOut, fixture.Observer.Items.Last().State);
    }

    [Fact]
    public async Task Workflow_response_missing_instruction_returns_the_accepted_delivery_identity()
    {
        using var fixture = new Fixture(mode: "WorkflowResponse");
        fixture.RetainedResponse = new(RuntimeStandaloneHttpResponseState.Missing);
        await fixture.InvokeAsync();
        Assert.Equal(502, fixture.Http.Response.StatusCode);
        Assert.Equal("ResponseMissing", fixture.Response().GetProperty("code").GetString());
        Assert.Equal(fixture.Receipt.Item.OutboxItemId, fixture.Response().GetProperty("deliveryId").GetString());
        Assert.Equal(1, fixture.Port.Calls);
    }

    [Fact]
    public async Task Unavailable_transport_persistence_refuses_before_acceptance()
    {
        using var fixture = new Fixture(); fixture.Observer.Supported = false;
        await fixture.InvokeAsync();
        Assert.Equal(503, fixture.Http.Response.StatusCode);
        Assert.Equal(0, fixture.Port.Calls);
    }

    [Fact]
    public async Task Http_wait_input_is_detached_and_raw_replay_intent_excludes_route_resolution_and_secret_headers()
    {
        using var fixture = new Fixture();
        fixture.Http.Request.Headers["Authorization"] = "Bearer hidden";
        fixture.Http.Request.Headers["Cookie"] = "session=hidden";
        fixture.Http.Request.Headers["X-Api-Key"] = "hidden";
        fixture.Http.Request.Headers["X-Correlation-Id"] = "correlation";
        await fixture.InvokeAsync();
        var invocation = fixture.Port.Invocation!;
        await Assert.ThrowsAsync<TriggerOperationException>(() => fixture.SourceContext.GetAsync().AsTask());
        Assert.NotNull(invocation.WaitCandidate);
        var input = invocation.WaitCandidate.Input!.Value.Deserialize<HttpRequestModel>(Elsa.Serialization.Core.JsonBaseline.Options)!;
        Assert.Equal("{\"amount\":18446744073709551615}", input.Body);
        Assert.False(input.Headers.ContainsKey("Authorization"));
        Assert.False(input.Headers.ContainsKey("Cookie"));
        Assert.False(input.Headers.ContainsKey("X-Api-Key"));
        Assert.Equal("correlation", Assert.Single(input.Headers["X-Correlation-Id"]));
        Assert.Equal(HttpEndpoint.ActivityType, invocation.WaitCandidate.ProviderId);
        Assert.Equal("/workflows/http/orders", invocation.SubmittedIntent!.Value.GetProperty("path").GetString());
        Assert.False(invocation.SubmittedIntent.Value.TryGetProperty("routeValues", out _));
        Assert.False(invocation.SubmittedIntent.Value.TryGetProperty("reservation", out _));

        // A renamed template parameter changes selected resume inputs without changing incoming request intent.
        var first = new HttpTriggerSourceContext(new HttpContextAccessor { HttpContext = fixture.Http }, new Access(fixture.Reservation.Scope.Persistence));
        first.Bind(fixture.Reservation); first.CaptureRequest(new(input.Path, input.Method, input.Headers, input.Query, input.Body,
            new Dictionary<string, string> { ["id"] = "42" }), fixture.Reservation.StimulusHash, input.Path);
        var second = new HttpTriggerSourceContext(new HttpContextAccessor { HttpContext = fixture.Http }, new Access(fixture.Reservation.Scope.Persistence));
        second.Bind(fixture.Reservation); second.CaptureRequest(new(input.Path, input.Method, input.Headers, input.Query, input.Body,
            new Dictionary<string, string> { ["accountId"] = "42" }), fixture.Reservation.StimulusHash, input.Path);
        var before = await first.GetAsync(); var after = await second.GetAsync();
        Assert.True(JsonElement.DeepEquals(before.SubmittedIntent!.Value, after.SubmittedIntent!.Value));
        Assert.NotEqual(before.WaitCandidate!.Fingerprint, after.WaitCandidate!.Fingerprint);
    }

    [Fact]
    public async Task Http_resource_policy_requires_the_actual_current_route_and_authorized_capture_and_is_cleared_after_transport()
    {
        using var fixture = new Fixture();
        var row = new StandaloneTrigger("trigger", "HTTP", "http", 1, JsonSerializer.SerializeToElement(new { }), 1, 1, 1,
            TriggerDesiredState.Paused, new(TriggerManagementKind.Studio), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "creator", tenantId: fixture.Reservation.Scope.TenantId);
        var signal = new StandaloneTriggerSignal(row.Id, "key", StandaloneHttpTriggerSource.Descriptor.PayloadSchema, JsonSerializer.SerializeToElement(new { }));
        Assert.False(await fixture.SourceContext.AuthorizeAsync(row, signal));
        fixture.SourceContext.Bind(fixture.Reservation);
        Assert.False(await fixture.SourceContext.AuthorizeAsync(row, signal));
        fixture.SourceContext.CaptureRequest(new("orders", "POST", new Dictionary<string, string[]>(), new Dictionary<string, string[]>(), "{}",
            new Dictionary<string, string>()), fixture.Reservation.StimulusHash, "orders");
        Assert.True(await fixture.SourceContext.AuthorizeAsync(row, signal)); // Pause alone does not remove access to an accepted receipt.
        Assert.False(await fixture.SourceContext.AuthorizeAsync(row, new("another-trigger", "key", signal.PayloadSchema, signal.Payload)));
        fixture.SourceContext.Clear();
        Assert.False(await fixture.SourceContext.AuthorizeAsync(row, signal));
        await Assert.ThrowsAsync<TriggerOperationException>(() => fixture.SourceContext.GetAsync().AsTask());
    }

    [Theory]
    [InlineData(0, false)] [InlineData(1, true)] [InlineData(2, false)]
    public async Task Http_source_authority_requires_exactly_one_owning_reservation_policy(int policyCount, bool supported)
    {
        using var fixture = new Fixture(policyCount: policyCount);
        Assert.Equal(supported, fixture.SourceContext.SupportsResourceAuthorization);
        fixture.SourceContext.Bind(fixture.Reservation);
        fixture.SourceContext.CaptureRequest(new("orders", "POST", new Dictionary<string, string[]>(), new Dictionary<string, string[]>(), "{}",
            new Dictionary<string, string>()), fixture.Reservation.StimulusHash, "orders");
        var row = new StandaloneTrigger("trigger", "HTTP", "http", 1, JsonSerializer.SerializeToElement(new { }), 1, 1, 1,
            TriggerDesiredState.Paused, new(TriggerManagementKind.Studio), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "creator", tenantId: fixture.Reservation.Scope.TenantId);
        Assert.Equal(supported, await fixture.SourceContext.AuthorizeAsync(row,
            new(row.Id, "key", StandaloneHttpTriggerSource.Descriptor.PayloadSchema, JsonSerializer.SerializeToElement(new { }))));
    }

    private sealed class Fixture : IDisposable
    {
        private static readonly DateTimeOffset Now = new(2026, 11, 6, 10, 0, 0, TimeSpan.Zero);
        internal readonly DefaultHttpContext Http = new();
        internal readonly Reader Reader;
        internal readonly Port Port;
        internal readonly Observer Observer = new();
        internal readonly ProcessorProbe Processor;
        internal readonly RuntimeIngressReservation Reservation;
        internal readonly RuntimeIngressAdmissionReceipt Receipt;
        internal RuntimeStandaloneHttpResponse RetainedResponse { get; set; } = new(RuntimeStandaloneHttpResponseState.Pending);
        internal readonly string CapturedMode;
        internal readonly HttpTriggerSourceContext SourceContext;
        private readonly ServiceProvider services;
        private readonly StandaloneHttpTriggerMiddleware middleware;
        internal Fixture(bool partial = false, string mode = "AsyncFanOut", string body = "{\"amount\":18446744073709551615}", int maxBytes = 1024,
            TimeSpan? timeout = null, int policyCount = 1, bool withProcessor = false)
        {
            CapturedMode = mode;
            var scope = new TriggerScope(new("physical-http-scope"), "actual-tenant");
            Reservation = new("reservation", scope, HttpEndpointRouting.StimulusType, HttpEndpointStimulus.Hash("orders", "POST"),
                RuntimeIngressReservation.StandaloneTriggerOwner, "trigger", 1, 1, new Dictionary<string, string> {
                    [HttpEndpointRouting.TemplateMetadataKey] = "orders", [HttpEndpointRouting.MethodMetadataKey] = "post",
                    [HttpEndpointRouting.AuthorizeMetadataKey] = bool.FalseString, ["http:standaloneMode"] = mode });
            Reader = new([Reservation]);
            var payload = JsonSerializer.SerializeToElement(new { payload = new { amount = 1 }, trigger = new { configuration = new { http = new { mode } } } });
            var actor = new WorkflowExecutionAuthoritySnapshot("standalone-trigger", "source");
            var producer = StandaloneHttpTriggerSource.Descriptor;
            var requestFingerprint = RuntimeStandaloneIngressSource.ComputeRequestFingerprint(scope.Persistence, scope.TenantId, "trigger", "Http", "key",
                producer.PayloadSchema, payload, actor);
            var source = new RuntimeStandaloneIngressSource(1, Now, scope.Persistence, scope.TenantId,
                new(scope.Persistence.Value), "trigger", 1, 1, "Http", "key", requestFingerprint, producer.PayloadSchema, payload,
                partial ? RuntimeIngressAdmissionPolicy.AcceptAvailable : RuntimeIngressAdmissionPolicy.RequireAll, actor);
            var recipient = new RuntimeSubscriptionRecipient("recipient", "private-subscription-a", 1, 1, "private-definition", "slot", 1, "publication",
                new("artifact", "producer", "producer-version", "1", "hash"),
                new("reference", "Published", "published", "1", "private-definition", "version", "1", "publication", "slot"),
                new string('a', 64), 1, 1, new Dictionary<string, JsonElement>(), actor, scope.TenantId, source.Partition,
                new(1, scope.Persistence, source.OutboxItemId, "private-subscription-a"));
            var selection = new RuntimeSubscriptionDelivery(1, source.OutboxItemId, source.Fingerprint, scope.Persistence, [recipient],
                partial ? [new("private-subscription-b", 1, "Admission", "target-unavailable")] : [], [new("recipient", RuntimeRecipientPhase.Pending)]);
            Receipt = new(RuntimePostCommitOutboxItem.CreateStandaloneIngress(source, selection), false);
            Port = new(Receipt);
            Processor = new(Receipt.Item.OutboxItemId);
            var collection = HttpEndpointAuthorizationFixture.Services().AddPersistenceCore(scope.Persistence.Value);
            new Elsa.Workflows.Runtime.Http.WorkflowsRuntimeStandaloneHttpFeature().ConfigureServices(collection);
            if (withProcessor) collection.AddSingleton<IRuntimePostCommitOutboxProcessor>(Processor);
            collection.AddScoped<IRuntimeStandaloneHttpResponseReader>(provider => new RetainedReader(
                provider.GetRequiredService<IPersistenceAccessContextAccessor>(), scope, Receipt.Item.OutboxItemId, () => RetainedResponse));
            services = collection.BuildServiceProvider();
            Http.RequestServices = services;
            Http.Request.Method = "POST"; Http.Request.Path = "/workflows/http/orders";
            Http.Request.ContentType = "application/json"; Http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            Http.Request.Headers["Idempotency-Key"] = "key"; Http.Response.Body = new MemoryStream();
            var accessor = new Access(scope.Persistence);
            SourceContext = new HttpTriggerSourceContext(new HttpContextAccessor { HttpContext = Http }, accessor,
                reservationPolicies: Enumerable.Repeat(Assert.Single(services.GetServices<IIngressReservationPolicy>()), policyCount));
            Port.ReadContext = () => SourceContext.GetAsync();
            var authorization = services.GetRequiredService<HttpEndpointAuthorization>();
            middleware = new(new OrdersRoute(), new HttpWorkflowTriggerIndex(new RuntimeTriggerCapabilities(true), authorization), accessor,
                Microsoft.Extensions.Options.Options.Create(new HttpEndpointOptions { MaxRequestBodyBytes = maxBytes, SyncRequestTimeout = timeout ?? TimeSpan.FromSeconds(3) }),
                SourceContext, NullLogger<StandaloneHttpTriggerMiddleware>.Instance, authorization, Reader, Port, Observer,
                bodyParser: new HttpRequestBodyParser(), scopes: services.GetRequiredService<IPersistenceOperationScopeFactory>(), deliveryStore: Port);
        }
        internal Task InvokeAsync() => middleware.InvokeAsync(Http, _ => throw new InvalidOperationException("The reserved source must own the request."));
        internal JsonElement Response() => JsonDocument.Parse(((MemoryStream)Http.Response.Body).ToArray()).RootElement.Clone();
        public void Dispose() => services.Dispose();
    }
    private sealed class OrdersRoute : IRouteTable
    {
        public IReadOnlyList<HttpRoute> Routes => [new("orders", null, "a trigger")];
        public void Replace(IReadOnlyCollection<HttpRoute> routes) => throw new NotSupportedException();
        public HttpRouteMatch? Match(string method, string path) =>
            path == "orders" ? new(Routes[0], new Dictionary<string, string>()) : null;
    }
    private sealed class ProcessorProbe(string acceptedItemId) : IRuntimePostCommitOutboxProcessor
    {
        internal int Calls { get; private set; }
        internal Action? OnProcess { get; set; }

        public ValueTask<RuntimePostCommitOutboxProcessResult> ProcessAsync(int limit, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A request must not deliver whichever request is due first.");

        public ValueTask DeliverAsync(string outboxItemId, CancellationToken cancellationToken)
        {
            Assert.Equal(acceptedItemId, outboxItemId);
            Calls++;
            OnProcess?.Invoke();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RetainedReader(IPersistenceAccessContextAccessor access, TriggerScope expected, string sourceId,
        Func<RuntimeStandaloneHttpResponse> read) : IRuntimeStandaloneHttpResponseReader
    {
        public ValueTask<RuntimeStandaloneHttpResponse> ReadAsync(TriggerScope scope, string sourceOutboxItemId, CancellationToken cancellationToken)
        {
            Assert.Equal(expected, scope);
            Assert.Equal(scope.Persistence, access.Current.RequireScope());
            Assert.Equal(sourceId, sourceOutboxItemId);
            return ValueTask.FromResult(read());
        }
    }

    private sealed class Access(PersistenceScope scope) : IPersistenceAccessContextAccessor
    { public PersistenceAccessContext Current => PersistenceAccessContext.Scoped(scope); }
    private sealed class Reader(IReadOnlyList<RuntimeIngressReservation> rows) : IRuntimeIngressReservationReader
    {
        internal IReadOnlyList<RuntimeIngressReservation> Rows = rows;
        public bool SupportsReservations => true;
        public ValueTask<RuntimeIngressReservation?> FindAsync(TriggerScope scope, string type, string hash, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Rows.FirstOrDefault(row => row.Scope == scope && row.StimulusType == type && row.StimulusHash == hash));
        public ValueTask<RuntimeIngressReservationPage> ListAsync(TriggerScope scope, RuntimeIngressReservationQuery query, CancellationToken cancellationToken = default) => ValueTask.FromResult(new RuntimeIngressReservationPage(Rows.Where(row => row.Scope == scope).ToArray(), null));
        public ValueTask<RuntimeIngressReservationPage> ListInScopeAsync(PersistenceScope scope, RuntimeIngressReservationQuery query, CancellationToken cancellationToken = default) => ValueTask.FromResult(new RuntimeIngressReservationPage(Rows.Where(row => row.Scope.Persistence == scope && (query.StimulusHash is null || row.StimulusHash == query.StimulusHash)).ToArray(), null));
    }
    private sealed class Port(RuntimeIngressAdmissionReceipt receipt) : IStandaloneTriggerIngress<StandaloneHttpTriggerSource>, IRuntimeIngressDeliveryStore
    {
        internal int Calls; internal StandaloneTriggerSignal? Signal; internal StandaloneTriggerAdmissionRefusedException? Refusal; internal bool Replayed;
        internal Func<ValueTask<StandaloneTriggerInvocationContext>>? ReadContext;
        internal StandaloneTriggerInvocationContext? Invocation;
        public async ValueTask<StandaloneTriggerIngressResult> AdmitAsync(StandaloneTriggerSignal signal, CancellationToken cancellationToken = default)
        {
            Calls++; Signal = signal;
            if (ReadContext is not null) Invocation = await ReadContext();
            if (Refusal is not null) throw Refusal;
            return new StandaloneTriggerIngressResult(
                receipt.Item.OutboxItemId, Replayed, receipt.Item.SubscriptionDelivery.Recipients.Select(item => item.SubscriptionId).ToArray(),
                receipt.Item.SubscriptionDelivery.Refusals.Select(item => new StandaloneTriggerIngressRefusal(item.SubscriptionId, item.ReasonCode)).ToArray());
        }
        public ValueTask<RuntimePostCommitOutboxItem?> FindDeliveryAsync(TriggerScope scope, string sourceId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<RuntimePostCommitOutboxItem?>(receipt.Item.StandaloneIngress.Scope == scope.Persistence && receipt.Item.StandaloneIngress.TenantId == scope.TenantId &&
                receipt.Item.OutboxItemId == sourceId ? receipt.Item : null);
    }
    private sealed class Observer : IRuntimeIngressTransportObserver
    {
        internal bool Supported = true; internal readonly List<RuntimeIngressTransportObservation> Items = [];
        public bool SupportsObservations => Supported;
        public ValueTask RecordAsync(TriggerScope scope, RuntimeIngressTransportObservation observation, CancellationToken cancellationToken = default)
        { Items.Add(observation); return ValueTask.CompletedTask; }
    }
}
