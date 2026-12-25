using Elsa.Workflows.Runtime.Api.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Runtime.Api.Tests;

public sealed class RuntimeStorageOutageTests
{
    [Theory]
    [InlineData("GET", true)]
    [InlineData("DELETE", true)]
    [InlineData("POST", false)]
    public async Task Only_a_request_that_can_be_repeated_invites_an_automatic_retry(string method, bool invites)
    {
        var context = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider() };
        context.Request.Method = method;
        context.SetEndpoint(new Endpoint(null, new EndpointMetadataCollection(new RuntimeProblemShapeMetadata("starting a run", true, true, null)), "start"));

        Assert.True(await RuntimeHttpFaultRenderer.WriteAsync(context, new InvalidOperationException("Wrapped.", new TimeoutException())));

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Equal(invites, context.Response.Headers.ContainsKey("Retry-After"));
    }
}
