using System.Text.Json;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Http.Kernel;
using Elsa.Activities.Http.Models;
using Xunit;
using static Elsa.Activities.Http.Tests.HttpResponseInstructionFixture;

namespace Elsa.Activities.Http.Tests;

public sealed class WriteHttpResponseExecutionTests
{
    [Fact]
    public async Task UnassignedStatusCodeUsesTheActivityDefault()
    {
        Assert.Equal(200, (await ExecuteAsync(new() { Body = Text("ok") })).StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task NonpositiveStatusCodeDefaultsToTwoHundred(int statusCode)
    {
        Assert.Equal(200, (await ExecuteAsync(new() { StatusCode = statusCode })).StatusCode);
    }

    [Fact]
    public async Task ReturnsTheStatusBodyContentTypeAndHeadersInOneInstruction()
    {
        var activity = new WriteHttpResponse
        {
            StatusCode = 202,
            Body = Text("accepted"),
            ContentType = "text/plain",
            Headers = new Dictionary<string, string[]> { ["X-Custom"] = ["first"] }
        };

        var instruction = await ExecuteAsync(activity);

        Assert.Equal(202, instruction.StatusCode);
        Assert.Equal("accepted", instruction.Body!.Value.GetString());
        Assert.Equal("text/plain", instruction.ContentType);
        Assert.Equal(["first"], instruction.Headers["X-Custom"]);
    }

    [Fact]
    public async Task A_header_keeps_every_value()
    {
        var response = await ExecuteAsync(new() { Headers = new Dictionary<string, string[]> { ["X-Custom"] = ["first", "second"] } });

        Assert.Equal(["first", "second"], response.Headers!["X-Custom"]);
    }

    [Fact]
    public async Task A_header_the_host_owns_faults()
    {
        var transition = await RunAsync(new WriteHttpResponse { Headers = new Dictionary<string, string[]> { ["Set-Cookie"] = ["a=1"] } });

        Assert.Equal("http.headers.invalid", transition.Fault?.Code);
        Assert.Null(transition.Effects);
    }

    private static async Task<HttpResponseInstruction> ExecuteAsync(WriteHttpResponse activity) =>
        (await RunAsync(activity)).Result!.Value.Deserialize<HttpResponseInstruction>(Elsa.Serialization.Core.JsonBaseline.Options)!;

    private static async Task<ActivityTransition> RunAsync(IActivity activity) =>
        await activity.ExecuteAsync(new("run-1", "write-response", "-", 0, "effect-1"));
}
