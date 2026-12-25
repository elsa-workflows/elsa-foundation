using System.Net;
using System.Text;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.TestSupport.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>Spec 1250 FR-008 on the kernel host (#6339): text content is sent whenever it is not null, empty text included.</summary>
public sealed class SendHttpRequestContentKernelTests
{
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("h\u00e9\u20ac")]
    public async Task Text_content_is_sent_byte_for_byte_with_its_content_type(string content)
    {
        var (body, contentType) = await SendAsync(content);

        Assert.Equal(Encoding.UTF8.GetBytes(content), body);
        Assert.Equal("application/json; charset=utf-8", contentType);
    }

    [Fact]
    public async Task Null_content_sends_no_body_and_no_content_type()
    {
        var (body, contentType) = await SendAsync(null);

        Assert.Null(body);
        Assert.Null(contentType);
    }

    private static async Task<(byte[]? Body, string? ContentType)> SendAsync(string? content)
    {
        var workflow = MapRegisteredHttp(Executable(SendHttp("send",
        [
            Literal("Url", "https://partner.example/items/7", "Uri"), Literal("Method", "POST"),
            Literal("Content", content), Literal("ContentType", "application/json")
        ])));
        using var handler = new Recorder();
        using var services = HttpServices(handler);
        var model = HttpModel(workflow, services);

        var turn = await (await NativeTurn.StartAsync(model, workflow)).FinishJobsAsync(model);

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        return Assert.Single(handler.Sent);
    }

    private sealed class Recorder : HttpMessageHandler
    {
        public List<(byte[]? Body, string? ContentType)> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent.Add(request.Content is { } content
                ? (await content.ReadAsByteArrayAsync(cancellationToken), content.Headers.ContentType?.ToString())
                : (null, null));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") };
        }
    }
}
