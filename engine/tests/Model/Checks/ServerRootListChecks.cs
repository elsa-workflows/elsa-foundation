using Elsa.Workflows.Engine.Actors;
using System.Text.Json;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.EntityFrameworkCore;
using Actor = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;
using PublicKinds = Elsa.Actors.Core.Kinds;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class ServerRootListChecks
{
    private const string CorrelationId = "actor-list-approval";

    internal static ActorQuery ApprovalQuery() => new(Actor.ActorType, ActorStatus.Running,
        new Dictionary<string, string> { ["definition"] = DirectApprovalWorkflow.Definition, [NativeLabels.CorrelationId] = CorrelationId },
        Parked: false);

    internal static async Task<int> RunAsync(PageToken? saved)
    {
        var connection = ServerDatabase.Connection;
        var options = new DbContextOptionsBuilder<EngineDb>().UseServer(connection).Options;
        EngineDb Open() => ProductStore.OpenServer(options);
        var store = new ComposedStore(Open);
        var admission = new RootAdmission(Open, TimeSpan.FromHours(1));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        var blue = EmbeddedActorTenant.Bind("list-blue");
        var query = ApprovalQuery();
        var stateVersion = new NativeExecutionModel(new WorkflowRegistry(), new NativeOptions()).StateVersion;
        await using var db = Open();
        if (saved is null)
        {
            var empty = await ServerDatabase.IsEmptyAsync(db, ct);
            Check(empty, "Use an empty database dedicated to the actor-list fixture.");
            await ProductStore.PrepareAsync(Open, ct);
        }
        var reads = store.OpenRootReads(await admission.OpenJournalCursorAsync(ct), 2);
        var foundation = new ServerFoundation(admission, reads, Actor.ActorType, (scope, _) => scope == blue);
        var api = await ProductStore.OpenReadsAsync(store, Open, ct, pageSize: 2);

        if (saved is not null)
        {
            // The cold process opens the projection after the owner state column and journal have been renamed.
            var first = await api.ListAsync(blue, query, cancellationToken: ct);
            var next = await api.ListAsync(blue, query with
            {
                Labels = new Dictionary<string, string> { [NativeLabels.CorrelationId] = CorrelationId, ["definition"] = DirectApprovalWorkflow.Definition }
            }, saved, ct);
            var final = await api.ListAsync(blue, query, next.Next, ct);
            var actual = first.Items.Concat(next.Items).Concat(final.Items).Select(v => v.Header.Ref.Id).ToArray();
            Check(first.Items.Count == 2 && next is { Items.Count: 2, Next: not null } && final is { Items.Count: 1, Next: null } &&
                actual.Distinct().Count() == 5 && actual.SequenceEqual(actual.Order(StringComparer.Ordinal)),
                "a saved token crosses a fresh process and three bounded pages with the owner state and journal unavailable");
            var listed = first.Items[0];
            var point = await api.GetAsync(blue, listed.Header.Ref, ct);
            Check(point is not null && point.Header.Ref == listed.Header.Ref && point.Header.Tenant == listed.Header.Tenant &&
                point.Header.Status == listed.Header.Status && point.Header.Type == listed.Header.Type &&
                point.Header.TypeData == listed.Header.TypeData &&
                query.Labels!.All(label => point.Header.Labels[label.Key] == label.Value) && point.AsOf > 0 &&
                await api.GetAsync(blue, new ActorRef("not a reference"), ct) is null,
                "a cold point lookup reads committed metadata and the database clock with the owner state and journal unavailable");
            Check(await Refused(blue, WithLabel("definition", "another-definition")) &&
                await Refused(blue, WithLabel(NativeLabels.CorrelationId, "another-correlation")),
                "a saved continuation rejects either changed label value with the same key set");
            Check(await Refused(blue, query with { Status = ActorStatus.Finished }) &&
                await Refused(blue, query with { Labels = null }) && await Refused(blue, query with { To = 10 }) &&
                await Refused(blue, query with { Parked = null }) && await Refused(blue, query with { Type = null }),
                "continuations are bound to every query filter");
            var tampered = new PageToken((saved.Value.Value[0] == 'A' ? 'B' : 'A') + saved.Value.Value[1..]);
            try { await api.ListAsync(blue, query, tampered, ct); throw new InvalidOperationException("Accepted modified token."); }
            catch (ArgumentException) { }
            try { await api.TailAsync(blue, first.Items[0].Header.Ref, saved, ct); throw new InvalidOperationException("Accepted list token on tail."); }
            catch (ArgumentException) { }
            Check(new[] { first, next, final }.All(page => page.AsOf > 0 && page.Items.All(item => item.AsOf == page.AsOf)),
                "each returned page has its own database clock");
            Check(first.Items.Concat(next.Items).Concat(final.Items).All(HasNativeStateVersion),
                "the cold projection keeps the state version in the type header");
            Console.WriteLine($"passed projection restart {Environment.ProcessId}");
            return 0;
        }

        var workflow = new WorkflowRuntime(foundation, api);
        var approvals = new List<ActorRef>();
        for (var i = 0; i < 5; i++) approvals.Add(await Start(blue, "approval-" + i));
        var neighbor = new ActorRef(await ServerMultiRootClient.CallSecondaryAsync(ct, "operator-start"));
        var unusual = await Start(blue, "odd-labels");
        var completed = await Start(blue, "completed", "terminal");
        var recased = await Start(blue, "recased", "Terminal");
        Check((await api.ListAsync(blue, query, cancellationToken: ct)).Items.Count == 0 &&
            await api.GetAsync(blue, unusual, ct) is null, "admitted creators do not project uncommitted actors");
        var approvalDefinition = Wf.Workflow(DirectApprovalWorkflow.Definition, TestWf.Sequence("approval-flow",
            Wf.SetCorrelationId("list-correlation", CorrelationId), DirectApprovalWorkflow.Approval("approve")));
        var registry = new WorkflowRegistry().Add(approvalDefinition)
            .Add(Wf.Workflow("terminal", TestWf.Node<Gate>("approval"))).Add(Wf.Workflow("Terminal", TestWf.Node<Gate>("approval")));
        var prepared = await ServerNativeRootOwner.PrepareAsync(store, "root-list", 0, registry, 16, ct);
        await using (var owner = await prepared.TryActivateAsync(ct) ?? throw new InvalidOperationException("Expected a fresh partition owner."))
        {
            while (await api.GetAsync(blue, completed, ct) is null || await api.GetAsync(blue, recased, ct) is null || await store.ReadFirstRootAsync(ServerMultiRootClient.Secondary, neighbor.Id, ct) is null) await Pump(owner);
            await Send(blue, completed, "finish", NativeKinds.Resume, Gate.Open("approval", "done"));
            PageToken? beforeSuspend = null;
            while (await api.TailAsync(blue, approvals[0], beforeSuspend, ct) is { Next: { } nextPage })
                beforeSuspend = nextPage;
            Check(beforeSuspend is not null, "the completed replay supplies a journal bookmark for the suspend check");
            await Send(blue, approvals[0], "suspend", PublicKinds.Suspend);
            while ((await store.ReadFirstRootAsync(blue.Tenant, completed.Id, ct))?.Status != InstanceStatus.Finished ||
                (await store.ReadFirstRootAsync(blue.Tenant, approvals[0].Id, ct))?.Suspended != true) await Pump(owner);
            var all = await Collect(blue, query);
            Check(all.Select(row => row.Header.Ref).ToHashSet().IsSupersetOf(approvals), "public list projects all committed approvals");
            Check(all.All(HasNativeStateVersion), "the public type header projects the Native state version");
            using var header = JsonDocument.Parse(all.Single(row => row.Header.Ref == approvals[0]).Header.TypeData);
            Check(header.RootElement.GetProperty("Suspended").GetBoolean() &&
                (await api.TailAsync(blue, approvals[0], beforeSuspend, ct)).Items.Count == 0,
                "a journal-silent suspension updates the persisted public metadata");
            Check(all.All(row => row.Park is null), "suspension leaves the parked filter false");
        }

        await Send(blue, unusual, "odd-labels", "unused");
        var image = (await store.ReadFirstRootAsync(blue.Tenant, unusual.Id, ct))!;
        var input = (await admission.ReadPendingDirectAsync(blue.Tenant, unusual.Id, ct)).Single();
        var writer = new ComposedStore(Open);
        await writer.PrepareOwnerAsync(ct);
        writer.BindWorkerNode();
        await writer.HeartbeatAsync("list-metadata", Defaults.Lease, ct);
        var ownerFence = await writer.TakeAsync(0, "list-metadata", Defaults.Lease, cancellationToken: ct)
            ?? throw new InvalidOperationException("Expected the released test partition.");
        var odd = new Dictionary<string, string> { ["\0"] = "\uD800", ["\\u0000"] = "\uFFFD", ["with/slash"] = "\\\0", ["a_b"] = "v ", ["axb"] = "v" };
        var current = (await writer.LoadAsync([image.Actor.Id], ct)).Single();
        var relabelled = FormatFixture.Relabel(current, image.TypeData, odd, input);
        Check((await writer.CommitAsync(new(0, ownerFence.Epoch, ownerFence.Position, Defaults.Lease, false,
            [relabelled], [], []), ct)).Landed,
            "the fenced writer accepts ordinal labels that PostgreSQL text cannot hold");
        Check(await db.Database.SqlQuery<bool>($"""
            SELECT "DefinitionKey" IS NULL AND "CorrelationKey" IS NULL AS "Value" FROM "elsa_engine_actor_list"
            WHERE "Tenant" = {blue.Tenant} AND "Reference" = {unusual.Id}
            """).SingleAsync(ct), "a turn that removes the definition and correlation labels also clears their search keys");
        var definitions = await api.CountByLabelAsync(blue, Actor.ActorType, "definition", ct);
        Check(definitions.Counts.Count == 3 && definitions.Counts[DirectApprovalWorkflow.Definition] == approvals.Count &&
            definitions.Counts["terminal"] == 1 && definitions.Counts["Terminal"] == 1,
            "the tenant's actors are counted by the exact value of a label");
        Check(definitions.Unlabelled is [var without] && without.Header.Ref == unusual && without.Header.Labels.Count == odd.Count,
            "an actor without the label is returned instead of counted");
        Check(await api.CountByLabelAsync(blue, Actor.ActorType.ToUpperInvariant(), "definition", ct) is { Counts.Count: 0, Unlabelled.Count: 0 },
            "a count by label only takes actors of the exact type");
        foreach (var label in odd)
        {
            var counted = await api.CountByLabelAsync(blue, Actor.ActorType, label.Key, ct);
            Check(counted.Counts.Count == 1 && counted.Counts[label.Value] == 1 && counted.Unlabelled.All(row => row.Header.Ref != unusual),
                "an actor is counted by the original UTF-16 code units of its label");
            var asked = new ActorQuery(Labels: new Dictionary<string, string> { [label.Key] = label.Value });
            var match = await api.ListAsync(blue, asked, cancellationToken: ct);
            Check(match.Items is [var row] && row.Header.Ref == unusual && row.Header.Labels[label.Key] == label.Value,
                "projection filters and returns the original UTF-16 label code units");
        }
        Check((await api.ListAsync(blue, new(Labels: new Dictionary<string, string> { ["\0"] = "\uFFFD" }), cancellationToken: ct)).Items.Count == 0,
            "escaped label values cannot match a different value or a different key");

        // A stale index entry must never substitute for the exact label. Use the same keys as the five approvals.
        var definitionKey = await db.Database.SqlQuery<byte[]>($"""
            SELECT "DefinitionKey" AS "Value" FROM "elsa_engine_actor_list"
            WHERE "Tenant" = {blue.Tenant} AND "Reference" = {approvals[0].Id}
            """).SingleAsync(ct);
        var correlationKey = await db.Database.SqlQuery<byte[]>($"""
            SELECT "CorrelationKey" AS "Value" FROM "elsa_engine_actor_list"
            WHERE "Tenant" = {blue.Tenant} AND "Reference" = {approvals[0].Id}
            """).SingleAsync(ct);
        Check(await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_actor_list" SET "DefinitionKey" = {definitionKey}, "CorrelationKey" = {correlationKey}
            WHERE "Tenant" = {blue.Tenant} AND "Reference" = {unusual.Id}
            """, ct) == 1, "an unrelated actor has the same search keys as the approvals");
        foreach (var label in query.Labels!)
        {
            var filter = new ActorQuery(Labels: new Dictionary<string, string> { [label.Key] = label.Value });
            var matches = await Collect(blue, filter);
            Check(matches.Count == approvals.Count && matches.Select(item => item.Header.Ref).ToHashSet().SetEquals(approvals),
                $"the {label.Key} index still requires an exact label match");
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_actor_list" SET "DefinitionKey" = NULL, "CorrelationKey" = NULL
            WHERE "Tenant" = {blue.Tenant} AND "Reference" = {unusual.Id}
            """, ct);

        var rollbackFilter = new ActorQuery(Labels: new Dictionary<string, string> { ["transient"] = "rollback" });
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var uncommitted = DurableKeyJson.Write(new { image.Model, image.Definition, image.TypeData,
                Labels = rollbackFilter.Labels!.ToArray(), EscapedState = false });
            Check(await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "elsa_engine_actor" SET "Header" = {uncommitted}, "Revision" = "Revision" + 1,
                    "WriteRevision" = "Revision" + 1
                WHERE "Tenant" = {blue.Tenant} AND "Reference" = {unusual.Id}
                """, ct) == 1, "the database stages a projection change before commit");
            var committed = await api.GetAsync(blue, unusual, ct);
            Check((await api.ListAsync(blue, rollbackFilter, cancellationToken: ct)).Items.Count == 0 &&
                committed is not null && committed.Header.Labels.Count == odd.Count &&
                odd.All(label => committed.Header.Labels.GetValueOrDefault(label.Key) == label.Value),
                "a separate public reader sees only committed projection metadata");
            await transaction.RollbackAsync(ct);
        }
        Check((await api.ListAsync(blue, rollbackFilter, cancellationToken: ct)).Items.Count == 0 &&
            (await api.ListAsync(blue, new(Labels: odd), cancellationToken: ct)).Items.Single().Header.Ref == unusual,
            "rollback preserves the prior persisted metadata");

        var terminal = (await api.ListAsync(blue, new(Status: ActorStatus.Finished), cancellationToken: ct)).Items.Single();
        var ended = terminal.Header.EndedAt!.Value;
        Check(await api.GetAsync(blue, completed, ct) is { Header: { Status: ActorStatus.Finished, EndedAt: var pointEnd } } &&
            pointEnd == ended, "point and list expose the same persisted terminal time");
        Check(terminal.Header.Ref == completed && (await api.ListAsync(blue, new(Status: ActorStatus.Finished, To: ended - 1), cancellationToken: ct)).Items.Count == 0 &&
            (await api.ListAsync(blue, new(Status: ActorStatus.Finished, To: ended), cancellationToken: ct)).Items is [var finished] && finished.Header.Ref == completed,
            "the list time of an ended actor is its persisted end");
        Check((await api.ListAsync(blue, query with { Parked = true }, cancellationToken: ct)).Items.Count == 0 &&
            (await api.ListAsync(blue, query with { Type = "wrong" }, cancellationToken: ct)).Items.Count == 0,
            "actor type and park state each restrict the list");

        Check((await api.ListAsync(blue, WithLabel("definition", "another-definition"), cancellationToken: ct)).Items.Count == 0 &&
            (await api.ListAsync(blue, WithLabel(NativeLabels.CorrelationId, "another-correlation"), cancellationToken: ct)).Items.Count == 0,
            "a fresh page requires both label values");
        var ready = await api.ListAsync(blue, query, cancellationToken: ct);
        Check(ready is { Items.Count: 2, Next: not null }, "a ready list issues a continuation");
        await db.Database.ExecuteSqlRawAsync("""UPDATE "elsa_engine_store_version" SET "StoreSchema" = "StoreSchema" + 1""", ct);
        try
        {
            await api.GetAsync(blue, completed, ct);
            throw new InvalidOperationException("Point lookup accepted an incompatible store format.");
        }
        catch (StoreFormatException) { }
        await db.Database.ExecuteSqlRawAsync("""UPDATE "elsa_engine_store_version" SET "StoreSchema" = "StoreSchema" - 1""", ct);
        Check(await api.GetAsync(blue, completed, ct) is { Header.Status: ActorStatus.Finished },
            "point lookup requires a readable store format");

        // Then invalidate the checkpoint and journal lookup paths.
        var page = await api.ListAsync(blue, query, cancellationToken: ct);
        Check(page.Items.Count == 2 && page.Next is not null && (await Collect(blue, query)).Count == 5,
            "the list returns every committed approval in pages");
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE "elsa_engine_actor" RENAME COLUMN "State" TO "FixtureOwnerState";
            ALTER TABLE "elsa_engine_journal" RENAME TO "FixtureJournalRows";
            """, ct);
        Check(await api.GetAsync(blue, neighbor, ct) is null, "a foreign reference is a miss on the point projection");
        await ServerMultiRootClient.CallSecondaryAsync(ct, "operator-list", neighbor.Id, page.Next!.Value.Value);
        Console.WriteLine($"projection-bookmark {page.Next!.Value.Value}");
        Console.WriteLine($"passed projection birth {Environment.ProcessId}");
        return 0;

        ActorQuery WithLabel(string name, string value) => query with
        {
            Labels = new Dictionary<string, string>(query.Labels!) { [name] = value }
        };

        bool HasNativeStateVersion(ActorView view)
        {
            using var header = JsonDocument.Parse(view.Header.TypeData);
            return header.RootElement.GetProperty("Version").GetInt32() == stateVersion;
        }

        async Task<ActorRef> Start(BoundScope scope, string id, string definition = DirectApprovalWorkflow.Definition) =>
            (await workflow.StartAsync(scope, id, NativeExecutionModel.Start(definition), cancellationToken: ct)).Actor!.Value;
        async Task Send(BoundScope scope, ActorRef actor, string id, string kind, string? payload = null) =>
            Check((await foundation.SendAsync(scope, new Target.Ref(actor), id, kind, payload, cancellationToken: ct)).Outcome == AdmissionOutcome.Accepted,
                "input admitted through the public surface");
        async Task Pump(OwnerActivation owner)
        {
            await owner.WokenAsync(null, ct);
            await owner.RunAsync(ct);
        }
        async Task<List<ActorView>> Collect(BoundScope scope, ActorQuery filter)
        {
            var items = new List<ActorView>();
            PageToken? from = null;
            do
            {
                var read = await api.ListAsync(scope, filter, from, ct);
                items.AddRange(read.Items);
                from = read.Next;
            } while (from is not null);
            return items;
        }
        async Task<bool> Refused(BoundScope scope, ActorQuery filter)
        {
            try { await api.ListAsync(scope, filter, saved, ct); return false; }
            catch (ArgumentException) { return true; }
        }
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
        Console.WriteLine($"ok {message}");
    }
}
