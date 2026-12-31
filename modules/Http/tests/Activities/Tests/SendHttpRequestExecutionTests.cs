using System.Net;
using Elsa.Activities.Http.Sending;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Activities.Http.Tests.SendHttpRequestTestSupport;

namespace Elsa.Activities.Http.Tests;

/// <summary>Verifies the outbound activity's outcomes and result using the production named client.</summary>
public sealed class SendHttpRequestExecutionTests
{
    // Values are built at run time from a Guid so no credential-shaped
    // literal sits in source; the stub answers without repeating any request header.
    private readonly string _headerValue = NewHeaderValue();
    private readonly List<IReadOnlyDictionary<string, string[]>> _requests = [];

    [Fact]
    public async Task SuccessfulResponse_WithoutExpectedCodes_EmitsDoneOutcome()
    {
        await using var host = NewHost(_ => Respond(HttpStatusCode.OK, "hello"));

        var run = await SendAsync(host);

        Assert.Equal("Done", run.Outcome);
    }

    [Fact]
    public async Task Response_MatchingExpectedCode_BranchesOnStatusCodeOutcome()
    {
        await using var host = NewHost(_ => Respond(HttpStatusCode.Created, "made"));

        var run = await SendAsync(host, expectedStatusCodes: [201, 202]);

        // Issue #926: a matching status branches on the outcome port named after its numeric code.
        Assert.Equal("201", run.Outcome);
    }

    [Fact]
    public async Task Response_NotMatchingExpectedCode_BranchesOnUnmatchedStatusCodeOutcome()
    {
        await using var host = NewHost(_ => Respond(HttpStatusCode.OK, "ok"));

        var run = await SendAsync(host, expectedStatusCodes: [201]);

        Assert.Equal(HttpActivityOutcomes.UnmatchedStatusCode, run.Outcome);
    }

    // Spec 1208 FR-002b: with expected codes configured the pinned set has no Done, so every response, matched or not,
    // completes with a named selection, never an unspecified one.
    [Theory]
    [InlineData(HttpStatusCode.Created, "201")]
    [InlineData(HttpStatusCode.OK, HttpActivityOutcomes.UnmatchedStatusCode)]
    public async Task With_expected_codes_every_response_completes_with_a_named_selection(HttpStatusCode status, string expected)
    {
        await using var host = NewHost(_ => Respond(status, "body"));

        var completion = await SendAsync(host, expectedStatusCodes: [201, 202]);

        Assert.Equal(expected, completion.Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task An_error_status_without_expected_codes_selects_Failed_after_one_request(HttpStatusCode status)
    {
        await using var host = NewHost(_ => Respond(status, "boom"));

        var run = await SendAsync(host);

        Assert.Equal(HttpActivityOutcomes.Failed, run.Outcome);
        Assert.Single(_requests);
    }

    [Fact]
    public async Task TransportFailure_EmitsFailedOutcome()
    {
        await using var host = NewHost(_ => throw new HttpRequestException("no route to host"));

        var run = await SendAsync(host);

        Assert.Equal(HttpActivityOutcomes.Failed, run.Outcome);
    }

    [Fact]
    public async Task Failing_when_the_request_fails_faults_instead_of_selecting_an_outcome()
    {
        await using var refused = NewHost(_ => throw new HttpRequestException("no route to host"));
        await using var late = NewHost(_ => throw new TaskCanceledException());
        await using var unavailable = NewHost(_ => Respond(HttpStatusCode.ServiceUnavailable, new string('x', 300_000)));

        Assert.Equal("http.request.failed", (await SendAsync(refused, failWhenRequestFails: true)).Fault?.Code);
        Assert.Equal("http.request.failed", (await SendAsync(late, failWhenRequestFails: true)).Fault?.Code);
        Assert.Contains("503", (await SendAsync(unavailable, failWhenRequestFails: true)).Fault?.Message, StringComparison.Ordinal);
        Assert.Contains("503", (await SendAsync(unavailable, expectedStatusCodes: [200], failWhenRequestFails: true)).Fault?.Message, StringComparison.Ordinal);
        Assert.Equal(HttpActivityOutcomes.ResponseTooLarge, (await SendAsync(unavailable, expectedStatusCodes: [503], failWhenRequestFails: true)).Outcome);
    }

    [Theory]
    [InlineData("authorization")]
    [InlineData("X-Api-Key")]
    [InlineData("Cookie")]
    public async Task An_authored_credential_header_is_refused_before_sending(string header)
    {
        await using var host = NewHost(_ => Respond(HttpStatusCode.OK, "hello"));

        var run = await SendAsync(host, requestHeaders: new Dictionary<string, string[]> { [header] = [_headerValue] });

        Assert.Equal("http.request.invalid", run.Fault?.Code);
        Assert.DoesNotContain(_headerValue, run.Fault!.Message, StringComparison.Ordinal);
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task A_bound_connection_without_a_connection_applier_faults_before_sending()
    {
        await using var host = NewHost(_ => Respond(HttpStatusCode.OK, "hello"));

        var run = await SendAsync(host, connection: new ConnectionReference("acme-api", "http"));

        Assert.Equal("http.connection.unavailable", run.Fault?.Code);
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task The_result_holds_only_the_response_and_no_request_header_value()
    {
        await using var host = NewHost(_ =>
        {
            var response = Respond(HttpStatusCode.OK, "stub body");
            response.Headers.Add("X-Stub", "answered");
            response.Headers.Add("Set-Cookie", "session=1");
            return response;
        });

        var run = await SendAsync(host, requestHeaders: new Dictionary<string, string[]> { ["X-Trace"] = [_headerValue] });

        var result = run.Result!.Value;
        Assert.DoesNotContain(_headerValue, result.GetRawText(), StringComparison.Ordinal);
        Assert.Equal("stub body", result.GetProperty("responseBody").GetString());
        // The stub's own headers only, without the cookie it set, and no request header.
        var responseHeaders = result.GetProperty("responseHeaders").EnumerateObject().Select(header => header.Name).Order(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["Content-Type", "X-Stub"], responseHeaders);
    }

    private ServiceProvider NewHost(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
        NewServices(StubTransport(request =>
        {
            lock (_requests)
                _requests.Add(request.Headers.ToDictionary(header => header.Key, header => header.Value.ToArray(), StringComparer.OrdinalIgnoreCase));
            return responder(request);
        }));
}
