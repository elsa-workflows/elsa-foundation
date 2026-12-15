using System.Text.Json;
using Elsa.Activities.Http.Kernel;
using Xunit;

namespace Elsa.Activities.Http.Tests;

public sealed class HttpWorkflowResponseTests
{
    [Theory]
    [InlineData("""{"StatusCode":201,"Headers":{"x-historical":"yes"},"Body":"reply","ContentType":"text/plain"}""", "x-historical")]
    [InlineData("""{"statusCode":201,"headers":{"X-Registered":["yes"]},"body":"reply","contentType":"text/plain"}""", "X-Registered")]
    public void Reads_the_retained_and_registered_response_wires(string json, string header)
    {
        using var document = JsonDocument.Parse(json);
        var response = Assert.IsType<Models.HttpResponseInstruction>(HttpWorkflowResponse.Read(document.RootElement));

        Assert.Equal(201, response.StatusCode);
        Assert.Equal("reply", response.Body?.GetString());
        Assert.Equal("text/plain", response.ContentType);
        Assert.Equal("yes", Assert.Single(response.Headers[header]));
    }
}
