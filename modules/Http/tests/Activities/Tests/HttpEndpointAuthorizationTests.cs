using System.Text;
using Xunit;
using static Elsa.Activities.Http.Tests.HttpEndpointAuthorizationFixture;

namespace Elsa.Activities.Http.Tests;

/// <summary>Who gets through to a workflow at a protected HTTP Endpoint, over the ASP.NET Core authentication pipeline.</summary>
public sealed class HttpEndpointAuthorizationTests
{
    [Theory]
    [InlineData(false, null, null, 202)]
    [InlineData(false, " ", null, 202)]
    [InlineData(true, null, null, 401)]
    [InlineData(true, null, "guest", 202)]
    [InlineData(true, ClerksPolicy, null, 401)]
    [InlineData(true, ClerksPolicy, "guest", 403)]
    [InlineData(true, ClerksPolicy, "clerk", 202)]
    [InlineData(false, ClerksPolicy, null, 401)]
    [InlineData(false, ClerksPolicy, "guest", 403)]
    [InlineData(true, "anyone", null, 401)]
    [InlineData(true, "unregistered", "clerk", 500)]
    [InlineData(false, "unregistered", "clerk", 500)]
    [InlineData(true, UnknownSchemePolicy, "clerk", 500)]
    public async Task Only_a_permitted_caller_reaches_the_workflow(bool authorize, string? policy, string? role, int status)
    {
        foreach (var starts in new[] { true, false })
        {
            var edge = new HttpWorkflowEdge();
            await edge.ServeAsync(HttpWorkflowEdge.Endpoint(starts, authorize, policy));

            var body = new ReadRecorder();
            var response = await edge.PostAsync(body, request => request.Headers[RoleHeader] = role);

            Assert.Equal(status, response.StatusCode);
            Assert.Equal(status == 202 ? 1 : 0, edge.Events.Keys.Count);
            Assert.Equal(status == 202, body.WasRead);
        }
    }

    [Fact]
    public async Task A_policy_that_disappeared_from_the_host_is_named_in_the_log_and_not_in_the_response()
    {
        var edge = new HttpWorkflowEdge();
        await edge.ServeAsync(HttpWorkflowEdge.Endpoint(starts: true, authorize: true, "unregistered"));

        var response = await edge.PostAsync(new MemoryStream(), request => request.Headers[RoleHeader] = "clerk");

        Assert.Contains(edge.Log.Errors, message => message.Contains("'unregistered'", StringComparison.Ordinal));
        Assert.DoesNotContain("unregistered", Encoding.UTF8.GetString(((MemoryStream)response.Body).ToArray()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "default authorization policy")]
    [InlineData(ClerksPolicy, "'clerks'")]
    public async Task A_host_without_sign_in_says_which_policy_it_cannot_enforce(string? policy, string named)
    {
        var refusal = await new HttpWorkflowEdge(canSignIn: false).Index.AdmitAsync([HttpWorkflowEdge.Endpoint(starts: true, authorize: true, policy)]);

        Assert.Contains(named, refusal?.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, null, true, null)]
    [InlineData(true, ClerksPolicy, true, null)]
    [InlineData(false, null, false, null)]
    [InlineData(true, null, false, "http.route.sign-in-unavailable")]
    [InlineData(false, ClerksPolicy, false, "http.route.sign-in-unavailable")]
    [InlineData(true, UnknownSchemePolicy, true, "http.route.sign-in-unavailable")]
    [InlineData(true, "unregistered", true, "http.route.unknown-policy")]
    [InlineData(false, "unregistered", true, "http.route.unknown-policy")]
    public async Task Publication_is_refused_when_the_host_cannot_protect_the_endpoint(bool authorize, string? policy, bool canSignIn, string? code)
    {
        var edge = new HttpWorkflowEdge(canSignIn);

        Assert.Equal(code, (await edge.Index.AdmitAsync([HttpWorkflowEdge.Endpoint(starts: false, authorize, policy)]))?.Code);
    }

    private sealed class ReadRecorder() : MemoryStream("body"u8.ToArray())
    {
        internal bool WasRead { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WasRead = true;
            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
