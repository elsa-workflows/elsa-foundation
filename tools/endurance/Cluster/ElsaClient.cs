using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Elsa.Activities;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Sequence.Activities;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows;
using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Endurance.Cluster;

/// <summary>A published workflow, as the Execute API and Dispatch Workflow name it.</summary>
internal sealed record PublishedWorkflow(string DefinitionId, string ArtifactId, string SourceReferenceId);

/// <summary>Calls the cluster over HTTP the way an application behind a load balancer does: each request goes to any ready host.</summary>
internal sealed class ElsaClient(IReadOnlyList<ElsaHost> hosts) : IDisposable
{
    private const string EndpointBase = "workflows/http/";

    // Longer than a normal answer takes and shorter than the longest pause, so a caller sometimes gives up on a frozen host.
    private readonly HttpClient _http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5), UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) };

    private string[] _signIn = [];

    public async Task LoginAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, "_elsa/identity/login", new { username = "admin", password = HostConfiguration.AdminPassword }, cancellationToken);
        if (IsFailure(response.StatusCode)) throw Unexpected("The sign-in", response.StatusCode, default);
        response.EnsureSuccessStatusCode();

        // The cookie is for HTTPS only, and a cookie container would keep it back. This client is behind the point where a proxy ends HTTPS.
        _signIn = [.. response.Headers.GetValues("Set-Cookie").Select(cookie => cookie.Split(';')[0])];
    }

    /// <summary>Publishes a new workflow. A name is used once, so that asking again after an unclear answer doesn't make a second one.</summary>
    public async Task<PublishedWorkflow> PublishAsync(string name, ICodeFirstWorkflow workflow, CancellationToken cancellationToken, string? persistenceMode = null)
    {
        var state = workflow.Compile(ActivityCatalogStableIds.VersionId("Elsa.Sequence", VersionAttribute.Of(typeof(Sequence)))!);
        if (persistenceMode is not null)
        {
            var options = state.StrategyOptions ?? new WorkflowStrategyOptions();
            options.PersistenceMode = persistenceMode;
            state = state with { StrategyOptions = options };
        }

        var submitted = await AskAsync(HttpMethod.Post, "design/workflows/definitions/submit", new { operationKey = name, name, state = await UseActivitiesOfHostAsync(state, cancellationToken) }, cancellationToken);
        var published = await AskAsync(HttpMethod.Post, $"publishing/workflows/{Text(submitted.GetProperty("version"), "id")}/publish", new { }, cancellationToken);
        return new(Text(submitted.GetProperty("definition"), "id"), Text(published, "artifactId"), Text(published, "sourceReferenceId"));
    }

    /// <summary>Withdraws a workflow and deletes it with all its versions. Its runs go on.</summary>
    public async Task DeleteAsync(PublishedWorkflow workflow, CancellationToken cancellationToken)
    {
        await AskAsync(HttpMethod.Delete, $"publishing/workflows/{workflow.DefinitionId}/slots/default", null, cancellationToken);
        await AskAsync(HttpMethod.Delete, $"design/workflows/definitions/{workflow.DefinitionId}", null, cancellationToken);
        await AskAsync(HttpMethod.Delete, $"design/workflows/definitions/{workflow.DefinitionId}/permanent", null, cancellationToken);
    }

    /// <summary>
    /// Starts a run through the API. The idempotency key makes it safe to ask again after an unclear answer, so this keeps asking
    /// until the cluster gives a clear one.
    /// </summary>
    /// <returns>The answer, and the id of the run when it was accepted. A start is only refused because another run excludes it.</returns>
    public async Task<(Answer Answer, string? RunId)> StartAsync<TRequest>(PublishedWorkflow workflow, TRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        // A refusal says nothing about an earlier request that got no clear answer: that one can still start a run.
        var refusal = Answer.Refused;
        while (true)
        {
            var (status, body) = await TryAsync(HttpMethod.Post, $"runtime/workflows/executables/{workflow.ArtifactId}/execute",
                new { inputs = WorkflowRequestInputs.Read(request), sourceReferenceId = workflow.SourceReferenceId, idempotencyKey }, cancellationToken);
            switch (status)
            {
                case HttpStatusCode.OK: return (Answer.Accepted, Text(body, "workflowExecutionId"));
                case HttpStatusCode.Conflict when Has(body, "reason", "AlreadyRunning"): return (refusal, null);
                case { } wrong when IsWrong(wrong): throw Unexpected("The start", wrong, body);
            }

            refusal = Answer.Unknown;
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
    }

    /// <summary>Calls an HTTP endpoint of a workflow once.</summary>
    public async Task<Answer> CallAsync(string path, object content, CancellationToken cancellationToken) =>
        await TryAsync(HttpMethod.Post, EndpointBase + path, content, cancellationToken) switch
        {
            (HttpStatusCode.Accepted, _) => Answer.Accepted,
            ({ } wrong, var body) when IsWrong(wrong) => throw Unexpected(path, wrong, body),
            _ => Answer.Unknown
        };

    /// <summary>Asks once to cancel a run.</summary>
    /// <returns>Whether Elsa confirmed it. If not, the run has ended already, or the caller has to ask again.</returns>
    public async Task<bool> CancelAsync(string runId, CancellationToken cancellationToken)
    {
        var (status, body) = await TryAsync(HttpMethod.Post, $"runtime/workflows/instances/{runId}/cancel", new { }, cancellationToken);
        return status is { } failed && IsFailure(failed) ? throw Unexpected("The cancellation", failed, body) : status is HttpStatusCode.OK;
    }

    public void Dispose() => _http.Dispose();

    /// <summary>A workflow names the version of each activity, and the packages in the image have other versions than this build.</summary>
    private async Task<JsonNode> UseActivitiesOfHostAsync(WorkflowDefinitionState state, CancellationToken cancellationToken)
    {
        var catalog = await AskAsync(HttpMethod.Get, "design/activities/catalog", null, cancellationToken);
        var json = JsonSerializer.Serialize(state, JsonBaseline.Options);
        foreach (var activity in catalog.GetProperty("activities").EnumerateArray())
            json = Regex.Replace(json, $"\"{Regex.Escape(Text(activity, "activityTypeKey"))}@[^\"]+\"", $"\"{Text(activity, "activityVersionId")}\"");
        return JsonNode.Parse(json)!;
    }

    /// <summary>Asks for something that may be asked twice, until the cluster gives a clear answer. No fault lasts as long as this waits.</summary>
    private async Task<JsonElement> AskAsync(HttpMethod method, string path, object? content, CancellationToken cancellationToken)
    {
        var waited = Stopwatch.StartNew();
        for (var askedBefore = false; ; askedBefore = true)
        {
            var (status, body) = await TryAsync(method, path, content, cancellationToken);
            switch (status)
            {
                case HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.NoContent: return body;
                case HttpStatusCode.NotFound when askedBefore && method == HttpMethod.Delete: return body; // An earlier attempt deleted it.
                // An earlier attempt is still at work, or has just finished.
                case HttpStatusCode.Conflict when askedBefore && Has(body, "errorCode", "slot_revision_conflict"): break;
                case null or HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests: break;
                case { } wrong: throw Unexpected(path, wrong, body);
            }

            if (waited.Elapsed > TimeSpan.FromMinutes(10))
                throw new TimeoutException($"{path} got no clear answer in ten minutes. The last status was {(int?)status}: {body}");
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
    }

    /// <returns>The status is null when no useful answer came, so the caller has to ask again.</returns>
    private async Task<(HttpStatusCode? Status, JsonElement Body)> TryAsync(HttpMethod method, string path, object? content, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(method, path, content, cancellationToken);
            if (response.StatusCode is HttpStatusCode.Unauthorized)
            {
                await LoginAsync(cancellationToken);
                return (null, default);
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return (response.StatusCode, body.StartsWith('{') ? JsonSerializer.Deserialize<JsonElement>(body) : default);
        }
        catch (Exception lost) when (lost is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return (null, default);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? content, CancellationToken cancellationToken)
    {
        while (true)
        {
            var ready = hosts.Where(host => host.IsReady).ToArray();
            if (ready.Length == 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                continue;
            }

            var host = ready[Random.Shared.Next(ready.Length)];
            try
            {
                using var request = new HttpRequestMessage(method, new Uri(host.Address, path)) { Content = content is null ? null : JsonContent.Create(content, options: JsonBaseline.Options) };
                request.Headers.Add("Cookie", _signIn);
                return await _http.SendAsync(request, cancellationToken);
            }
            catch (HttpRequestException refused) when (refused.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
            {
                // The host is down and never saw the request, so another host can have it.
                await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
            }
        }
    }

    /// <summary>Whether the cluster said no, or failed. During a fault it may only ask to come back later.</summary>
    private static bool IsWrong(HttpStatusCode status) => IsFailure(status) || (int)status is >= 400 and < 500 && status is not HttpStatusCode.TooManyRequests;

    private static bool IsFailure(HttpStatusCode status) => (int)status >= 500 && status is not HttpStatusCode.ServiceUnavailable;

    private static bool Has(JsonElement body, string property, string value) =>
        body.ValueKind is JsonValueKind.Object && body.TryGetProperty(property, out var actual) && actual.ValueEquals(value);

    private static InvalidOperationException Unexpected(string request, HttpStatusCode status, JsonElement body) => new($"{request} was answered with {(int)status}: {body}");

    private static string Text(JsonElement element, string property) => element.GetProperty(property).GetString()!;
}
