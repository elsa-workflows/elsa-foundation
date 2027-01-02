using Elsa.Decisions.Design;
using System.Net;
using System.Net.Http.Json;

namespace Elsa.Decisions.Api.Tests;

public sealed class PublishDecisionEndpointTests
{
    [Fact]
    public async Task Retrying_a_publish_after_a_later_publication_returns_the_original_version()
    {
        await using var fixture = await ApiFixture.Create();
        var asset = await fixture.CreateAsset();
        var path = $"/decisions/{asset.Id}";
        var publish = new PublishDecisionRequest("first", asset.Revision);
        using var first = await fixture.Send(HttpMethod.Post, path + "/publish", publish);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var original = await first.Content.ReadAsByteArrayAsync();

        using var current = await fixture.Send(HttpMethod.Get, path);
        var revision = (await current.Content.ReadFromJsonAsync<DecisionAssetView>())!.Revision;
        using var next = await fixture.Send(HttpMethod.Post, path + "/publish", new PublishDecisionRequest("next", revision));
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        var second = await next.Content.ReadFromJsonAsync<DecisionVersionView>();
        Assert.Equal(2, second!.Number);

        using var replay = await fixture.Send(HttpMethod.Post, path + "/publish", publish);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(original, await replay.Content.ReadAsByteArrayAsync());
        using var after = await fixture.Send(HttpMethod.Get, path);
        Assert.Equal(second.Id, (await after.Content.ReadFromJsonAsync<DecisionAssetView>())!.PublishedVersionId);
    }

    [Theory]
    [InlineData(true, "The exact decision candidate, case revision or operation content is unavailable.")]
    [InlineData(false, "The expected decision revision or operation identity does not match.")]
    public async Task A_conflicting_operation_or_stale_revision_returns_a_safe_conflict(bool reuseOperation, string message)
    {
        await using var fixture = await ApiFixture.Create();
        var asset = await fixture.CreateAsset();
        var path = $"/decisions/{asset.Id}/publish";
        using var first = await fixture.Send(HttpMethod.Post, path, new PublishDecisionRequest("publish", asset.Revision));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var request = reuseOperation
            ? new PublishDecisionRequest("publish", "changed-revision")
            : new PublishDecisionRequest("new-operation", asset.Revision);
        using var conflict = await fixture.Send(HttpMethod.Post, path, request);
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "conflict", message);
    }

    [Theory]
    [InlineData(false, "The decision request is malformed or unsupported.")]
    [InlineData(true, "The request exceeds its supported size.")]
    public async Task Invalid_publish_bodies_are_rejected_before_accessing_the_asset(bool oversized, string message)
    {
        await using var fixture = await ApiFixture.Create();
        var body = oversized ? new string('x', 2 * 1024 * 1024) : "invalid";
        using var response = await fixture.Send(HttpMethod.Post, "/decisions/unknown/publish", body);
        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid", message);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code, string message)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<DecisionProblem>();
        Assert.Equal(code, problem!.Code);
        Assert.Equal(message, problem.Message);
        Assert.True(problem.Diagnostics is null or { Count: 0 });
    }
}
