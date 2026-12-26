using System.Net;
using Elsa.Api.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Xunit;

namespace Elsa.Foundation.Hosting.Tests;

public sealed class DatabaseOutageResponseTests
{
    [Theory]
    [InlineData("GET", 1)]
    [InlineData("DELETE", 1)]
    [InlineData("POST", null)]
    public async Task An_outage_is_answered_with_503_and_only_a_request_that_is_safe_to_repeat_is_invited_back(string method, int? retryAfter)
    {
        await using var app = await StartAsync(_ => throw new InvalidOperationException("Unable to find the user.", new TimeoutException()));

        using var response = await app.GetTestClient().SendAsync(new HttpRequestMessage(new HttpMethod(method), "/"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(retryAfter, response.Headers.RetryAfter?.Delta?.TotalSeconds);
        Assert.DoesNotContain("Unable to find the user", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    public static TheoryData<Exception> OtherFailures =>
    [
        new InvalidOperationException("A defect."),
        // What a slow call to another service looks like, such as an identity provider.
        new HttpRequestException("The provider is slow.", new TaskCanceledException("Too slow.", new TimeoutException()))
    ];

    [Theory]
    [MemberData(nameof(OtherFailures))]
    public async Task Any_other_failure_passes_through(Exception failure)
    {
        await using var app = await StartAsync(_ => throw failure);

        Assert.Same(failure, await Record.ExceptionAsync(() => app.GetTestClient().GetAsync("/")));
    }

    [Fact]
    public async Task An_answer_that_has_begun_is_not_replaced()
    {
        await using var app = await StartAsync(async context =>
        {
            await context.Response.WriteAsync("begun");
            await context.Response.Body.FlushAsync();
            throw new TimeoutException();
        });

        using var response = await app.GetTestClient().GetAsync("/", HttpCompletionOption.ResponseHeadersRead);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await Assert.ThrowsAnyAsync<Exception>(() => response.Content.ReadAsStringAsync());
    }

    private static async Task<WebApplication> StartAsync(RequestDelegate request)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.UseDatabaseOutageResponse();
        app.Run(request);
        await app.StartAsync();
        return app;
    }
}
