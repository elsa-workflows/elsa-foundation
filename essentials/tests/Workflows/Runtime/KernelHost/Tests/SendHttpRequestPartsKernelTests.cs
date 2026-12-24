using System.Net;
using System.Text;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// #6339, as decided there: a request header takes an array of values, a content that is empty text sends an empty body
/// with its media type, and a credential header is still refused.
/// </summary>
public sealed class SendHttpRequestPartsKernelTests
{
    [Fact]
    public async Task A_header_with_several_values_sends_each_value()
    {
        var (turn, sent) = await SendAsync(Literal("RequestHeaders", new Dictionary<string, object> { ["Accept"] = new[] { "application/json", "text/plain" } }));

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Equal(["application/json", "text/plain"], Assert.Single(sent).Headers["Accept"]);
    }

    [Fact]
    public async Task A_header_array_with_one_value_sends_that_value()
    {
        var (turn, sent) = await SendAsync(Literal("RequestHeaders", new Dictionary<string, object> { ["X-Tenant"] = new[] { "north" } }));

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Equal(["north"], Assert.Single(sent).Headers["X-Tenant"]);
    }

    [Fact]
    public async Task Empty_text_content_sends_an_empty_body_with_its_media_type()
    {
        var (turn, sent) = await SendAsync(Literal("Content", "", "String"), Literal("ContentType", "application/xml", "String"));

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        var request = Assert.Single(sent);
        Assert.Equal(0, request.Body?.Length);
        Assert.Equal("application/xml", request.MediaType);
    }

    /// <summary>Control: no content is no body, whatever the media type.</summary>
    [Fact]
    public async Task Null_content_sends_no_body()
    {
        var (turn, sent) = await SendAsync(Literal("Content", null, "String"), Literal("ContentType", "application/xml", "String"));

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Null(Assert.Single(sent).Body);
    }

    /// <summary>Control: each value of an array passes the checks a single value does, and none is dropped quietly.</summary>
    [Theory]
    [InlineData("north\r\nX-Injected: 1")]
    [InlineData(null)]
    public async Task A_header_array_with_an_invalid_value_sends_nothing(string? value)
    {
        var (turn, sent) = await SendAsync(Literal("RequestHeaders", new Dictionary<string, object> { ["X-Tenant"] = new[] { "north", value } }));

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Empty(sent);
    }

    /// <summary>Control: a credential belongs to a Connection, as one value or as an array.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_authorization_header_sends_nothing(bool array)
    {
        object value = array ? new[] { "Bearer fixture" } : "Bearer fixture";
        var (turn, sent) = await SendAsync(Literal("RequestHeaders", new Dictionary<string, object> { ["Authorization"] = value }));

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Empty(sent);
    }

    private static async Task<(NativeTurn Turn, IReadOnlyList<Sent> Requests)> SendAsync(params RuntimeInputBinding[] inputs)
    {
        var workflow = MapRegisteredHttp(Executable(SendHttp("send",
            [Literal("Url", "https://partner.example/items", "Uri"), Literal("Method", "POST", "String"), .. inputs])));
        using var handler = new Recorder();
        using var services = HttpServices(handler);
        var model = HttpModel(workflow, services);
        return (await (await NativeTurn.StartAsync(model, workflow)).FinishJobsAsync(model), handler.Requests);
    }

    private sealed record Sent(IReadOnlyDictionary<string, string[]> Headers, byte[]? Body, string? MediaType);

    private sealed class Recorder : HttpMessageHandler
    {
        public List<Sent> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(new(request.Headers.ToDictionary(header => header.Key, header => header.Value.ToArray(), StringComparer.OrdinalIgnoreCase),
                request.Content is { } content ? await content.ReadAsByteArrayAsync(cancellationToken) : null,
                request.Content?.Headers.ContentType?.MediaType));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok", Encoding.UTF8, "text/plain") };
        }
    }
}
