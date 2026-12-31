using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.Testing;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Server;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;
using PublicWorkflow = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static partial class EngineAuthoredEventChecks
{
    private sealed record EventStartPort(Func<ActorCore.BoundScope, IEventStartAdmissions> For,
        Func<ActorCore.BoundScope, ActorCore.ActorRef, string, CancellationToken, Task<RootStartProof>> Proof);

    internal static async Task<int> RunStartsAsync(string provider)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = stop.Token;
        var scope = ContractScopes.Bind(ContractScopes.LongestTenant("authored-events"));
        var other = ContractScopes.Bind("other");
        const string slot = "published-orders";
        const string eventKey = "event:Order";
        var registry = new WorkflowRegistry().Add(Producer("first-publisher", "Order", "old payload"))
            .Add(Producer("next-publisher", "Order", "new payload"))
            .Add(Wf.Workflow("null-publisher", TestWf.Publish("publish", "Order")));
        var chart = MapShipped(ExecutableOf("chart-start", "published-orders", Node("chart", Types.Flowchart,
            structure: Structure("elsa.flowchart.structure", new
            {
                startNodeId = "start",
                connections = new[] { new { source = new { nodeId = "start", port = "Done" }, target = new { nodeId = "seen" } } }
            }), slots: [Slot("Flowchart.Activities", EventNode(), SetOutput("seen", "seen", Result("value", "start", "Payload")))])));
        var native = MapShipped(ExecutableOf("native-start", "published-orders", Sequence("root", EventNode(),
            SetOutput("seen", "seen", Result("value", "start", "Payload")))));
        registry.Add(chart).Add(native);
        var old = Register(chart, "old-activation");
        var next = Register(native, "new-activation");
        var model = new PublicWorkflow([new NativeExecutionModel(registry, new FixtureNativeOptions { RunRegisteredLeaf = TestActivity.RunAsync })]);
        var directory = Directory.CreateTempSubdirectory("event-starts");
        try
        {
            var (open, ingress, reads, owner, eventPort, _) = await OpenAsync(model, provider, Path.Combine(directory.FullName, "store.db"), token, eventStarts: true, protectsStarts: true);
            await using var owned = owner;
            var events = eventPort ?? throw new InvalidOperationException("The event start port is missing.");
            Check(await events.For(scope).ApplyAsync(slot, 5, [old], token) == EventRegistrationResult.Applied &&
                  await events.For(other).ApplyAsync(slot, 5, [next], token) == EventRegistrationResult.Applied,
                "the same event and slot register independently for two bound tenants");
            await PublishAsync("first-publisher");
            var selectedOld = (await events.For(scope).ListPendingAsync(token)).Single();
            var firstTail = await events.For(scope).ReadPendingTailAsync(token);
            Check(selectedOld is { Revision: 5, Key: eventKey, Registration.ActivationId: "old-activation" } &&
                selectedOld.Payload == JsonSerializer.Serialize("old payload") && (await events.For(other).ListPendingAsync(token)).Count == 0,
                "an authored publication captures its exact active Flowchart source, trigger and payload in the producer checkpoint");

            Check(await events.For(scope).ApplyAsync(slot, 6, [next], token) == EventRegistrationResult.Applied &&
                  await events.For(scope).ApplyAsync(slot, 5, [], token) == EventRegistrationResult.Stale &&
                  await events.For(scope).ApplyAsync(slot, 6, [], token) == EventRegistrationResult.Conflict &&
                  await events.For(scope).ApplyAsync(slot, 6, [next], token) == EventRegistrationResult.Duplicate &&
                  !await events.For(scope).ConfirmDrainedAsync(slot, 5, token),
                "replacement linearizes at the provider revision and keeps accepted predecessor work pinned");
            {
                await using var db = open();
                var capturedDeadline = await db.Database.SqlQuery<bool>($"""
                    SELECT t."ReceiptUntil" = e."KeepUntil" AS "Value"
                    FROM "elsa_engine_event_start_target" t
                    JOIN "elsa_engine_event_publication" e ON e."Tenant" = t."Tenant" AND e."EventId" = {DurableKeyJson.Write(selectedOld.EventId)}
                    WHERE t."Tenant" = {scope.Tenant} AND t."Id" = {selectedOld.Id}
                    """).SingleAsync(token);
                Check(capturedDeadline, "the selected target keeps the publisher's exact accepted receipt deadline");
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "elsa_engine_event_start_target" SET "ReceiptUntil" = 1
                    WHERE "Tenant" = {scope.Tenant} AND "Id" = {selectedOld.Id}
                    """, token);
                Check(await events.For(scope).PruneSettledAsync(token) == 0 &&
                    (await events.For(scope).ListPendingAsync(token)).Single() == selectedOld &&
                    !await events.For(scope).ConfirmDrainedAsync(slot, 5, token),
                    "an elapsed publisher deadline cannot delete pending work or release its previous publication");
            }
            await PublishAsync("next-publisher");
            var pending = await events.For(scope).ListPendingAsync(token);
            Check(pending.Count == 2 && pending.Any(item => item == selectedOld),
                "the durable queue keeps the old start while selecting the new Native activation");
            var selectedNew = pending.Single(item => item.Revision == 6);
            Check(selectedNew.Registration == next && selectedNew.Payload == JsonSerializer.Serialize("new payload"),
                "a subsequent publish sees only the replacement registration");
            var nextTail = await events.For(scope).ReadPendingTailAsync(token);
            Check(firstTail > 0 && nextTail > firstTail &&
                (await events.For(scope).ReadPendingPageAsync(0, firstTail, 16, token)) is [{ Target: var earlier }] && earlier == selectedOld &&
                (await events.For(scope).ReadPendingPageAsync(firstTail, nextTail, 16, token)) is [{ Target: var later }] && later == selectedNew &&
                await events.For(other).ReadPendingTailAsync(token) == 0,
                "the fixed tenant scan visits earlier work and leaves later captured targets for the next pass");

            static ActorCore.StartSpec Unexpected(EventStartTarget _) => throw new InvalidOperationException("No start may be composed.");
            static ValueTask<bool> UnexpectedProtect(PendingRootStart _, CancellationToken __) =>
                throw new InvalidOperationException("No executable pin may be requested.");
            IEventStartAdmissions? pressureRelay = null;
            List<int> woken = [];
            if (provider == "server")
            {
                var pressure = RootAdmissionPressure.CreateDefault();
                var requests = ServerHosting.CreateRequests(open, "event-pressure", PublicWorkflow.ActorType,
                    deduplicationWindow: null, pressure, (_, _) => ValueTask.FromResult(true));
                pressureRelay = ServerHosting.BindEventStarts(open, scope, requests);
                var signal = IWakeSignal.InProcess();
                signal.Listen(target => woken.Add(target.Partition));
                requests.Wake!.AttachSignal(signal);
                await using var db = open();
                var keys = await db.Partitions.Select(partition => partition.Id).ToArrayAsync(token);
                pressure.RefreshBacklog(keys.ToDictionary(partition => partition, _ => pressure.HighWater() + 1));
                var full = await pressureRelay.AdmitAsync(selectedNew.Id, Compose, UnexpectedProtect, token);
                Check(full is { Outcome: ActorCore.AdmissionOutcome.Refused, Reason: ActorCore.RefusalReason.InboxFull, RetryAfter: not null } &&
                    (await pressureRelay.ListPendingAsync(token)).Contains(selectedNew),
                    "the Event relay observes owner pressure and retains the exact pending target");
                pressure.RefreshBacklog(keys.ToDictionary(partition => partition, _ => 0));
            }
            Check((await events.For(other).AdmitAsync(selectedOld.Id, Unexpected, UnexpectedProtect, token)).Reason == ActorCore.RefusalReason.TargetMismatch,
                "another tenant cannot read or admit a captured target by its opaque ID");

            Check((await events.For(scope).AdmitAsync(selectedOld.Id, target => target.Registration.Template with
                    { TypeData = next.Template.TypeData }, UnexpectedProtect, token)).Reason == ActorCore.RefusalReason.TargetMismatch,
                "the provider rejects a different executable header before asking for protection");

            PendingRootStart? abandoned = null;
            ValueTask<bool> RefuseProtection(PendingRootStart request, CancellationToken _)
            {
                abandoned = request;
                return ValueTask.FromResult(false);
            }
            var refused = await events.For(scope).AdmitAsync(selectedOld.Id, Compose, RefuseProtection, token);
            Check(refused.Reason == ActorCore.RefusalReason.TargetMismatch && abandoned is not null &&
                  await events.Proof(scope, abandoned.Actor, abandoned.Issuance, token) == RootStartProof.PreparationDisarmed &&
                  (await events.For(scope).ListPendingAsync(token)).Any(item => item == selectedOld),
                "a process can refuse one prepared pin and prove fenced absence while the exact accepted target survives");

            if (provider == "sqlite") await CheckCancelledStartAsync();

            var prepared = new System.Collections.Concurrent.ConcurrentDictionary<ActorCore.ActorRef, PendingRootStart>();
            var bothPrepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async ValueTask<bool> ProtectBoth(PendingRootStart request, CancellationToken ct)
            {
                Check(request.Tenant == scope.Tenant && request.TypeData == old.Template.TypeData,
                    "the prepared pin carries the captured source material in the bound tenant");
                if (!prepared.TryAdd(request.Actor, request)) throw new InvalidOperationException("Preparations must be distinct.");
                if (prepared.Count == 2) bothPrepared.TrySetResult();
                await bothPrepared.Task.WaitAsync(ct);
                return true;
            }
            var concurrent = await Task.WhenAll(events.For(scope).AdmitAsync(selectedOld.Id, Compose, ProtectBoth, token),
                events.For(scope).AdmitAsync(selectedOld.Id, Compose, ProtectBoth, token));
            var accepted = concurrent.Single(item => item.Outcome == ActorCore.AdmissionOutcome.Accepted);
            var actor = accepted.Actor!.Value;
            Check(concurrent.Single(item => item.Outcome == ActorCore.AdmissionOutcome.Duplicate).Actor == actor &&
                await events.Proof(scope, prepared.Values.Single(item => item.Actor != actor).Actor,
                    prepared.Values.Single(item => item.Actor != actor).Issuance, token) == RootStartProof.PreparationDisarmed,
                "racing protected attempts settle one birth and disarm the unused preparation");
            Check(await events.For(scope).ConfirmDrainedAsync(slot, 5, token),
                "the replaced registration can release its source pin after the final target transfers to its root pin");
            var ended = await OutputAsync(actor, "old payload");

            var newer = pressureRelay is null
                ? await events.For(scope).AdmitAsync(selectedNew.Id, Compose, (_, _) => ValueTask.FromResult(true), token)
                : await pressureRelay.AdmitAsync(selectedNew.Id, Compose, (_, _) => ValueTask.FromResult(true), token);
            Check(newer is { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: not null }, "the replacement's independent target is admitted");
            if (pressureRelay is not null)
            {
                await using var db = open();
                var partition = await db.Database.SqlQuery<int>($"""
                    SELECT "Partition" AS "Value" FROM "elsa_engine_root" WHERE "Reference" = {newer.Actor!.Value.Id}
                    """).SingleAsync(token);
                Check(woken.SequenceEqual([partition]), "an accepted Event start tells its partition's owner once");
                Check((await pressureRelay.AdmitAsync(selectedNew.Id, Unexpected, UnexpectedProtect, token)).Outcome == ActorCore.AdmissionOutcome.Duplicate &&
                    woken.Count == 1, "a repeated Event start wakes no owner");
            }
            await OutputAsync(newer.Actor!.Value, "new payload");

            await PublishAsync("null-publisher");
            var emptyPayload = (await events.For(scope).ListPendingAsync(token)).Single();
            Check(emptyPayload.Payload is null && emptyPayload.Registration == next, "an authored empty payload remains distinct from an absent target");
            var nullable = await events.For(scope).AdmitAsync(emptyPayload.Id, Compose, (_, _) => ValueTask.FromResult(true), token);
            Check(nullable is { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: not null }, "the no-payload event starts its selected Native entry");
            await OutputAsync(nullable.Actor!.Value, null);

            var command = JsonSerializer.Serialize(new ActorCore.OperatorCommand(ended.Selection!, ExpectedTarget: actor));
            Check((await ingress.SendAsync(scope, new ActorCore.Target.Ref(actor), "delete-selected", ActorCore.Kinds.Delete,
                command, cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted, "the exact Flowchart root is selected for retirement");
            await UntilAsync(async () => await reads.GetAsync(scope, actor, token) is null);
            await using (var db = open())
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE FROM "elsa_engine_start_receipt" WHERE "Tenant" = {scope.Tenant} AND "Reference" = {actor.Id}
                    """, token);
                var scrubbed = await db.Database.SqlQuery<bool>($"""
                    SELECT "Authority" IS NULL AND "Payload" IS NULL AS "Value" FROM "elsa_engine_event_start_target"
                    WHERE "Tenant" = {scope.Tenant} AND "Id" = {selectedOld.Id}
                    """).SingleAsync(token);
                Check(scrubbed, "settlement scrubs the selected target body while retaining immutable birth identity");
            }
            var priorPin = prepared[actor];
            Check(await events.Proof(scope, actor, priorPin.Issuance, token) == RootStartProof.BirthRetired &&
                (await events.For(scope).AdmitAsync(selectedOld.Id, Unexpected, UnexpectedProtect, token)) is
                    { Outcome: ActorCore.AdmissionOutcome.Duplicate, Actor: { } duplicate } && duplicate == actor,
                "retirement and ordinary receipt expiry preserve the exact target receipt without re-composing or pinning a new birth");
            {
                Check(await events.For(scope).PruneSettledAsync(token) == 0, "the late settlement opens a fresh physical replay window");
                await using var db = open();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "elsa_engine_event_start_target" SET "ReceiptUntil" = 1
                    WHERE "Tenant" = {scope.Tenant} AND "Id" = {selectedOld.Id}
                    """, token);
                Check(await events.For(other).PruneSettledAsync(token) == 0 && await events.For(scope).PruneSettledAsync(token) == 1 &&
                      await events.For(scope).PruneSettledAsync(token) == 0 &&
                      (await events.For(scope).AdmitAsync(selectedOld.Id, Unexpected, UnexpectedProtect, token)).Reason == ActorCore.RefusalReason.TargetMismatch &&
                      await events.Proof(scope, actor, priorPin.Issuance, token) == RootStartProof.BirthRetired,
                    "expired receipt pruning is scoped, preserves the retired birth, and cannot reissue the missing target");
            }
            Check(await events.For(scope).ApplyAsync(slot, 7, [], token) == EventRegistrationResult.Applied,
                "unpublish installs a newer tombstone");
            await PublishAsync("first-publisher");
            Check((await events.For(scope).ListPendingAsync(token)).Count == 0 && await events.For(scope).ConfirmDrainedAsync(slot, 6, token),
                "a publication after tombstone cannot select the retired slot");
            await stop.CancelAsync();
            return 0;

            async Task PublishAsync(string workflow)
            {
                var result = await ingress.SendAsync(scope, new ActorCore.Target.Start(Spec(workflow)), Guid.NewGuid().ToString("N"),
                    ActorCore.Kinds.Start, cancellationToken: token);
                var reference = result.Actor ?? throw new InvalidOperationException($"Publisher refused: {result}");
                await UntilAsync(async () => (await reads.GetAsync(scope, reference, token))?.Header.Status == ActorCore.ActorStatus.Finished);
                await MatchedAsync(open, token);
            }

            ActorCore.StartSpec Compose(EventStartTarget target)
            {
                var registration = target.Registration;
                var workflow = registry.Get(registration.ArtifactId);
                Check(target.Tenant == scope.Tenant && target.Key == eventKey && registration.ExecutableSelection == workflow.ExecutableSelection &&
                      registration.Node == "start",
                    "the relay binds the exact selected artifact, trigger and canonical material");
                return registration.Template with
                {
                    Input = NativeExecutionModel.Start(workflow.Id, definition: workflow.Definition, triggerNode: registration.Node,
                        trigger: target.Payload is null ? null : JsonNode.Parse(target.Payload)).Input
                };
            }

            // Another program holds the file when the host asks for the workflow, and the host gives up before it gets its turn.
            async Task CheckCancelledStartAsync()
            {
                using var caller = CancellationTokenSource.CreateLinkedTokenSource(token);
                await using var busy = open();
                await busy.Database.OpenConnectionAsync(token);
                var cancelled = false;
                try { await events.For(scope).AdmitAsync(selectedOld.Id, Compose, HoldFileAsync, caller.Token); }
                catch (OperationCanceledException) { cancelled = true; }
                await Task.Delay(500, token);
                Check(cancelled && (await events.For(scope).ListPendingAsync(token)).Contains(selectedOld), "a start does not go on after its caller gave up");

                async ValueTask<bool> HoldFileAsync(PendingRootStart prepared, CancellationToken stopping)
                {
                    await busy.Database.ExecuteSqlRawAsync("BEGIN IMMEDIATE", token);
                    _ = ReleaseAsync();
                    return true;
                }

                async Task ReleaseAsync()
                {
                    await Task.Delay(100, token);
                    await caller.CancelAsync();
                    await Task.Delay(200, token);
                    await busy.Database.ExecuteSqlRawAsync("ROLLBACK", token);
                }
            }

            async Task<ActorCore.ActorView> OutputAsync(ActorCore.ActorRef actorReference, string? expected)
            {
                ActorCore.ActorView? view = null;
                await UntilAsync(async () => (view = await reads.GetAsync(scope, actorReference, token))?.Header.Status == ActorCore.ActorStatus.Finished);
                var output = await ((Contract.IActorTerminalOutputReads)reads)
                    .ReadTerminalOutputAsync(scope, actorReference, view!.Header.EndedAt!.Value, true, token);
                Check(output?.Values is { } values && JsonNode.Parse(values) is JsonObject results &&
                    results.ContainsKey("seen") && results["seen"]?.GetValue<string>() == expected,
                    "the exact authored start consumes the captured payload at its selected Event node");
                return view;
            }

            async Task UntilAsync(Func<Task<bool>> check)
            {
                while (!await check()) await Task.Delay(20, token);
            }
        }
        finally { directory.Delete(recursive: true); }

        static Elsa.Workflows.Runtime.Core.Models.ExecutableNode EventNode() =>
            Node("start", Types.Event, [Literal("EventName", "Order", "String"), Literal("CanStartWorkflow", true, "Boolean")]);
        static EventStartRegistration Register(Workflow workflow, string activation) =>
            new("start", eventKey, activation, "source-" + activation, workflow.Id,
                workflow.ExecutableSelection!, PublicWorkflow.Start(NativeExecutionModel.Start(workflow)) with { Input = null });
    }
}
