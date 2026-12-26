using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using static Elsa.Workflows.Design.Tests.Infrastructure.CredentialLiteralTestSupport;
using AuthorizationHost = Elsa.Workflows.Design.Api.Tests.WorkflowsDesignApiContractTests.AuthorizationHost;

namespace Elsa.Workflows.Design.Api.Tests;

/// <summary>What restoring and deleting a version answers over HTTP. What they store is tested on real databases, by <c>VersionManagementScenarios</c>.</summary>
public sealed class VersionManagementEndpointTests
{
    private const string Version = "/design/workflows/versions/route-version";

    [Fact]
    public async Task A_restore_answers_with_the_new_version()
    {
        await using var host = await AuthorizationHost.StartAsync();

        using var response = await RestoreAsync(host, new { operationKey = "restore-op" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("restore-op", host.Domain.LastPromoteOperationKey);
        Assert.Equal("sample-version", (await ReadAsync(response)).GetProperty("id").GetString());
    }

    [Fact]
    public async Task A_restore_that_would_lose_changes_in_the_draft_asks_first()
    {
        await using var host = await AuthorizationHost.StartAsync();
        host.Domain.DefinitionDraftId = "route-draft";
        host.Domain.DraftState = State(ActivityVersionId, Bind(SensitiveKey, "Literal"));

        using var refused = await RestoreAsync(host, new { });

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("draft-has-changes", (await ReadAsync(refused)).GetProperty("errorCode").GetString());
        Assert.Empty(host.Domain.StateWrites);

        using var confirmed = await RestoreAsync(host, new { replaceDraftChanges = true });

        Assert.Equal(HttpStatusCode.Created, confirmed.StatusCode);
        Assert.Null(host.Domain.DraftState.RootActivity);
    }

    [Fact]
    public async Task A_delete_names_the_version_from_the_route()
    {
        await using var host = await AuthorizationHost.StartAsync();

        using var response = await SendAsync(host, HttpMethod.Delete, Version, new { operationKey = "delete-op", versionId = "body-version" });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("delete-op", host.Domain.LastVersionDeleteOperationKey);
        Assert.Equal("route-version", host.Domain.LastDeletedVersionId);
    }

    [Fact]
    public async Task A_refused_delete_says_why()
    {
        await using var host = await AuthorizationHost.StartAsync();
        host.Domain.VersionDeleteFailure = new WorkflowVersionInUseException("route-version", "Version 1.0.0 is published.");

        using var inUse = await SendAsync(host, HttpMethod.Delete, Version);

        Assert.Equal(HttpStatusCode.Conflict, inUse.StatusCode);
        var problem = await ReadAsync(inUse);
        Assert.Equal("version-in-use", problem.GetProperty("errorCode").GetString());
        Assert.Contains("Version 1.0.0 is published.", problem.ToString(), StringComparison.Ordinal);

        host.Domain.VersionDeleteFailure = new WorkflowVersionDeletionUnavailableException("route-version");
        using var unavailable = await SendAsync(host, HttpMethod.Delete, Version);
        Assert.Equal(HttpStatusCode.NotImplemented, unavailable.StatusCode);
    }

    /// <summary>The Manage permission is not enough: the owner of the workflow decides too.</summary>
    [Theory]
    [InlineData("trusted-read", true)]
    [InlineData("trusted-manage", false)]
    public async Task Someone_who_may_not_manage_the_workflow_changes_no_version(string identity, bool ownerAllows)
    {
        await using var host = await AuthorizationHost.StartAsync(services =>
            services.Replace(ServiceDescriptor.Scoped<IWorkflowDefinitionAuthorizer>(_ => new Owner(ownerAllows))));

        using var restore = await SendAsync(host, HttpMethod.Post, Version + "/restore", new { replaceDraftChanges = true }, identity);
        using var delete = await SendAsync(host, HttpMethod.Delete, Version, identity: identity);

        Assert.Equal(HttpStatusCode.Forbidden, restore.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        Assert.Empty(host.Domain.StateWrites);
        Assert.Null(host.Domain.LastDeletedVersionId);
    }

    private static Task<HttpResponseMessage> RestoreAsync(AuthorizationHost host, object body) => SendAsync(host, HttpMethod.Post, Version + "/restore", body);

    private static async Task<HttpResponseMessage> SendAsync(AuthorizationHost host, HttpMethod method, string path, object? body = null, string identity = "trusted-manage")
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation(AuthorizationHost.IdentityHeader, identity);
        return await host.Client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private sealed class Owner(bool allows) : IWorkflowDefinitionAuthorizer
    {
        public ValueTask<bool> CanReadAsync(string definitionId, CancellationToken cancellationToken = default) => new(allows);
        public ValueTask<bool> CanManageAsync(string definitionId, CancellationToken cancellationToken = default) => new(allows);
    }
}
