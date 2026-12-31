using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Elsa.Workflows.Engine.Testing;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Services;
using Xunit;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed partial class EnginePublishedExecuteTests
{
    private static async Task VerifyExecutableRetentionAsync(HttpClient http, string artifactId, string sourceId, int count,
        HttpStatusCode sourceStatus, CancellationToken token)
    {
        var executable = $"/runtime/workflows/executables/{Uri.EscapeDataString(artifactId)}";
        var inputs = $"{executable}/source-references/{Uri.EscapeDataString(sourceId)}/input-sources";
        using var provenance = await ReadAsync(executable + "/provenance");
        Assert.Equal(HttpStatusCode.OK, provenance.StatusCode);
        var retained = Assert.IsType<ExecutableProvenanceView>(await provenance.Content.ReadFromJsonAsync<ExecutableProvenanceView>(token));
        Assert.Equal(count, retained.RetainedExecutionCount);

        using var selected = await ReadAsync(executable + "?ref=" + Uri.EscapeDataString(sourceId));
        Assert.Equal(sourceStatus, selected.StatusCode);
        if (sourceStatus == HttpStatusCode.OK)
        {
            var detail = Assert.IsType<WorkflowExecutableDetailsView>(await selected.Content.ReadFromJsonAsync<WorkflowExecutableDetailsView>(token));
            Assert.Equal(sourceId, detail.ChosenReference?.SourceReferenceId);
            Assert.Equal("requested", detail.ChosenReference?.Selection);
        }
        using var forbidden = await ReadAsync(inputs);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var authored = await ReadAsync(inputs, publishing: true);
        Assert.Equal(sourceStatus, authored.StatusCode);

        async Task<HttpResponseMessage> ReadAsync(string url, bool publishing = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("X-Fixture-Subject", "accepted");
            request.Headers.Add("X-Fixture-Tenant", Scope.Value);
            request.Headers.Add("X-Fixture-Read", "yes");
            if (publishing) request.Headers.Add("X-Fixture-Publishing-Read", "yes");
            return await http.SendAsync(request, token);
        }
    }

    private sealed record ProjectedRun(ActorCore.IActorReads Reads, ActorCore.BoundScope Scope, ActorCore.ActorRef Actor,
        string Definition, ActorCore.History History)
    {
        internal async Task<ActorCore.ActorView> ReadAsync(ActorCore.ActorStatus status, bool parked, CancellationToken token)
        {
            ActorCore.ActorView? point;
            while ((point = await Reads.GetAsync(Scope, Actor, token)) is null ||
                point.Header.Status != status || (point.Park is not null) != parked)
                await Task.Delay(40, token);

            var filter = new ActorCore.ActorQuery(Type: Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.ActorType, Status: status,
                Labels: new Dictionary<string, string> { ["definition"] = Definition }, Parked: parked);
            var page = await Reads.ListAsync(Scope, filter, cancellationToken: token);
            var listed = Assert.Single(page.Items, view => view.Header.Ref == Actor);
            Assert.Equal(Scope.Tenant, listed.Header.Tenant);
            Assert.Equal(status, listed.Header.Status);
            Assert.Equal(Definition, listed.Header.Labels["definition"]);
            Assert.Equal(History, Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.DescribeRun(listed.Header)?.History);
            Assert.Equal(point.Park, listed.Park);
            Assert.Equal(point.Header.EndedAt, listed.Header.EndedAt);
            if (status == ActorCore.ActorStatus.Finished)
                Assert.True(listed.Header.EndedAt is > 0);
            else
                Assert.Null(listed.Header.EndedAt);
            if (parked || status == ActorCore.ActorStatus.Finished)
                Assert.NotEmpty(listed.Selection!);
            return listed;
        }
    }

    private static async Task VerifyTenantReadIsolationAsync(HttpClient http, ActorCore.IActorReads reads, ActorCore.BoundScope owner,
        ActorCore.ActorRef actor, string definition, CancellationToken token, ExecuteTiming? timing)
    {
        const string instances = "/runtime/workflows/instances";
        var foreign = ContractScopes.Bind("another-tenant");
        var missing = new ActorCore.ActorRef(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        timing?.Mark("tenant-read/direct-owner");
        Assert.Null(await reads.GetAsync(owner, missing, token));
        Assert.NotEmpty((await reads.InboxAsync(owner, actor, cancellationToken: token)).Items);

        timing?.Mark("tenant-read/direct-foreign");
        foreach (var reference in new[] { actor, missing })
        {
            Assert.Null(await reads.GetAsync(foreign, reference, token));
            var journal = await reads.TailAsync(foreign, reference, cancellationToken: token);
            Assert.Empty(journal.Items);
            Assert.Null(journal.Next);
            Assert.Null(journal.JournalHeadRevision);
            Assert.Null(journal.JournalCatchUpToken);
            Assert.Null(journal.JournalCancellation);
            var inbox = await reads.InboxAsync(foreign, reference, cancellationToken: token);
            Assert.Empty(inbox.Items);
            Assert.Null(inbox.Next);
        }

        timing?.Mark("tenant-read/instance-lists");
        using var ownList = await ReadAsync(ListUrl(actor), owner.Tenant);
        Assert.Equal(HttpStatusCode.OK, ownList.StatusCode);
        var visible = Assert.IsType<WorkflowInstanceListView>(await ownList.Content.ReadFromJsonAsync<WorkflowInstanceListView>(token));
        Assert.Equal(actor.Id, Assert.Single(visible.Items).WorkflowExecutionId);
        using var foreignList = await ReadAsync(ListUrl(actor), foreign.Tenant);
        using var missingList = await ReadAsync(ListUrl(missing), foreign.Tenant);
        Assert.Equal(HttpStatusCode.OK, foreignList.StatusCode);
        Assert.Equal(foreignList.StatusCode, missingList.StatusCode);
        Assert.Equal(await missingList.Content.ReadAsStringAsync(token), await foreignList.Content.ReadAsStringAsync(token));
        var empty = Assert.IsType<WorkflowInstanceListView>(await foreignList.Content.ReadFromJsonAsync<WorkflowInstanceListView>(token));
        Assert.Empty(empty.Items);

        timing?.Mark("tenant-read/recorded-value");
        var recordedValue = $"{instances}/{actor.Id}/activity-executions/fixture-step/value-evidence/1-1/payload";
        using var ungrantedValue = await ReadAsync(recordedValue, owner.Tenant);
        Assert.Equal(HttpStatusCode.Forbidden, ungrantedValue.StatusCode);
        using var foreignValue = await ReadAsync(recordedValue, foreign.Tenant, payloadGrant: true);
        Assert.Equal(HttpStatusCode.NotFound, foreignValue.StatusCode);
        using var ownValue = await ReadAsync(recordedValue, owner.Tenant, payloadGrant: true);
        Assert.Equal(HttpStatusCode.OK, ownValue.StatusCode);
        Assert.Equal(110, (await ownValue.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(token)).GetProperty("payload").GetInt32());

        using var ownHistory = await ReadAsync($"{instances}/{actor.Id}/history", owner.Tenant);
        var recorded = Assert.IsType<RuntimeHistoryPageView>(await ownHistory.Content.ReadFromJsonAsync<RuntimeHistoryPageView>(token)).Items[0];
        foreach (var unknown in new[] { "event", $"{long.MaxValue}:event" })
        {
            using var missingEvent = await ReadAsync($"{instances}/{actor.Id}/history/events/{unknown}", owner.Tenant);
            Assert.Equal(HttpStatusCode.NotFound, missingEvent.StatusCode);
        }
        // The phase names only a fixed endpoint, never the constructed request URL.
        foreach (var (phase, endpoint) in new[]
        {
            ("instance", ""), ("history", "/history"), ("history/event", $"/history/events/{Uri.EscapeDataString(recorded.HistoryEventId)}"),
            ("history/live", "/history/live"), ("history/occurrences", "/history/occurrences"),
            ("park", "/park")
        })
        {
            timing?.Mark($"tenant-read/{phase}/owner");
            using var ownRead = await ReadAsync($"{instances}/{actor.Id}{endpoint}", owner.Tenant);
            Assert.True(ownRead.StatusCode == HttpStatusCode.OK, $"The owner could not read '{endpoint}' ({ownRead.StatusCode}).");
            if (phase == "history/event")
                Assert.Equal(recorded.HistoryEventId,
                    (await ownRead.Content.ReadFromJsonAsync<RuntimeHistoryEventDetailsView>(token))?.Event.HistoryEventId);
            if (phase == "history/occurrences")
            {
                // Nothing was removed from this run, so its playback is whole.
                var playback = await ownRead.Content.ReadFromJsonAsync<RuntimeHistoryOccurrencePageView>(token);
                Assert.Equal(("complete", null), (playback?.State, playback?.Reason));
            }
            if (phase == "history/live")
                Assert.Equal("application/x-ndjson", ownRead.Content.Headers.ContentType?.MediaType);

            timing?.Mark($"tenant-read/{phase}/foreign");
            using var foreignRead = await ReadAsync($"{instances}/{actor.Id}{endpoint}", foreign.Tenant);
            timing?.Mark($"tenant-read/{phase}/missing");
            using var missingRead = await ReadAsync($"{instances}/{missing.Id}{endpoint}", foreign.Tenant);
            Assert.Equal(HttpStatusCode.NotFound, foreignRead.StatusCode);
            Assert.Equal(foreignRead.StatusCode, missingRead.StatusCode);
            timing?.Mark($"tenant-read/{phase}/compare-refusals");
            Assert.Equal(await missingRead.Content.ReadAsStringAsync(token), await foreignRead.Content.ReadAsStringAsync(token));
        }

        // The run can be read, and then the database of the identity store goes away.
        timing?.Mark("tenant-read/history/live/outage");
        using var lostGrant = await ReadAsync($"{instances}/{actor.Id}/history/live", owner.Tenant, subject: FixtureReadAuthorizer.OutageSubject);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, lostGrant.StatusCode);

        string ListUrl(ActorCore.ActorRef reference) =>
            $"{instances}/page?definitionId={Uri.EscapeDataString(definition)}&workflowExecutionId={reference.Id}";

        async Task<HttpResponseMessage> ReadAsync(string url, string tenant, bool payloadGrant = false, string? subject = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("X-Fixture-Subject", subject ?? (payloadGrant ? FixtureReadAuthorizer.PayloadSubject : FixtureReadAuthorizer.Subject));
            request.Headers.Add("X-Fixture-Tenant", tenant);
            request.Headers.Add("X-Fixture-Read", "yes");
            request.Headers.Add("X-Fixture-Inspect", "yes");
            if (payloadGrant) request.Headers.Add("X-Fixture-Resolve-Payload", "yes");
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        }
    }

    private sealed class FixtureReadAuthorizer : ICurrentSubjectPermissionAuthorizer
    {
        internal const string SessionRole = "fixture-reader";
        internal const string Subject = "read-verifier";
        internal const string PayloadSubject = "payload-verifier";
        internal const string OutageSubject = "outage-verifier";

        public ValueTask<CurrentSubjectPermissionResult> AuthorizeAsync(CurrentSubjectPermissionRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request.SubjectId == OutageSubject)
                throw new InvalidOperationException("Likely due to a transient failure.", new TimeoutException());
            // The fixture user has no saved role, so each live check has to pass on the role of the session.
            if (!request.SessionRoleIds.Contains(SessionRole))
                return ValueTask.FromResult(CurrentSubjectPermissionResult.Denied("The role of the session is missing."));
            var canInspect = request is { SubjectId: Subject or PayloadSubject, Permission: WorkflowRuntimePermissions.WorkflowRuntimeRead or
                HttpContextActivityExecutionInspectionAuthorizationContext.StructurePermission };
            var canResolve = request is { SubjectId: PayloadSubject, Permission:
                HttpContextActivityExecutionInspectionAuthorizationContext.SensitiveValuesPermission or
                HttpContextActivityExecutionInspectionAuthorizationContext.ResolveValuePayloadsPermission };
            return ValueTask.FromResult(canInspect || canResolve ? CurrentSubjectPermissionResult.Granted
                : CurrentSubjectPermissionResult.Denied("The fixture subject has no current read grant."));
        }
    }
}
