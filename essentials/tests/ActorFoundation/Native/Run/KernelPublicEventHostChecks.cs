using Elsa.ActorFoundation.TestSupport;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

internal static partial class KernelAuthoredEventChecks
{
    internal static async Task<int> RunPublicEventHostAsync(string provider, bool inBatch, bool protectedStarts, bool observeReplies = false,
        bool shipped = false)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = stop.Token;
        var scope = ContractScopes.Bind("event-host");
        var ambient = new object();
        var liveAmbient = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = new PublicEventActor(value => liveAmbient.TrySetResult(value));
        var directory = Directory.CreateTempSubdirectory("public-event-host-");
        var path = Path.Combine(directory.FullName, "events.db");
        var host = new RootPublicEventHost(model.Type, protectedStarts);
        try
        {
            var frames = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
            var (open, ingress, reads, owner, _, restart) = await OpenAsync(model, provider, path, inBatch, token, publicEventHost: host,
                observeReplies: observeReplies ? transport => new EventReplyObserver(transport, reply =>
                {
                    if (reply.Status is not null) frames.TrySetResult(reply);
                }) : null, shipped: shipped);
            await using (owner)
            {
                const string startKey = "outside-start";
                var creator = new Contract.StartSpec(model.Type, "held-recipient", "event start");
                if (protectedStarts)
                    await RequireRefusalAsync<NotSupportedException>(() => ingress.SetStartAsync(scope, startKey, "start", creator, token).AsTask());
                else
                    await ingress.SetStartAsync(scope, startKey, "start", creator, token);

                if (shipped)
                {
                    var keyed = new Contract.Target.Key("caller-key", creator);
                    if (protectedStarts)
                        await RequireRefusalAsync<NotSupportedException>(() => ingress.SendAsync(scope, keyed, "keyed", Contract.Kinds.Start,
                            cancellationToken: token).AsTask());
                    else
                    {
                        var started = await ingress.SendAsync(scope, keyed, "keyed", Contract.Kinds.Start, cancellationToken: token);
                        var duplicate = await ingress.SendAsync(scope, keyed, "keyed", Contract.Kinds.Start, cancellationToken: token);
                        Check(started is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null } &&
                            duplicate is { Outcome: Contract.AdmissionOutcome.Duplicate } && duplicate.Actor == started.Actor,
                            "the shipped generic host admits one exact caller-key life");
                    }
                }

                var startOnly = await RequestAsync(startKey, "single-wait-only", "unused", singleWait: true);
                Check(startOnly is { Error: "no waiter", Actor: null }, "a request for one wait does not reach a publication start");
                var startReply = await RequestAsync(startKey, "creator", "start item");
                Check(protectedStarts ? startReply.Error == "no waiter" :
                    startReply is { Channel: "held-event", Error: null } && startReply.Item?.ToString() == "start item",
                    "the durable host authority decides whether a public wait can create an actor");

                var live = await ingress.SendAsync(scope, new Contract.Target.Start(new(model.Type, "live-waiter", "fixture")),
                    "waiter", Contract.Kinds.Start, cancellationToken: token);
                Check(live is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: not null }, "the fixture has a durable live waiter");
                await using (var db = open())
                    while (!await db.Subscriptions.AnyAsync(item => item.Key == scope.Tenant + "_" + PublicEventActor.Key &&
                        item.Wait == "live", token))
                        await Task.Delay(25, token);

                var liveReply = await RequestAsync(PublicEventActor.Key, "live", "live item", ambient, singleWait: true);
                Check(liveReply is { Status: Contract.ActorStatus.Finished, Error: null } && liveReply.Actor == live.Actor,
                    "the Event host returns the exact actor that answered a request for one live wait");
                Check(liveAmbient.Task.IsCompletedSuccessfully && ReferenceEquals(liveAmbient.Task.Result, ambient),
                    "the live Event actor receives the caller's exact nonnull Ambient object");
                if (observeReplies)
                    Check(frames.Task.IsCompletedSuccessfully && frames.Task.Result is { Channel: null, Error: null } frame &&
                        frame.Tenant == scope.Tenant, "the observer saw the tenant-bound terminal reply on the protected hosted node");
                var details = await reads.GetAsync(scope, live.Actor!.Value, token);
                Check(details is not null && DurableKeyJson.Read<string[]>(details.Header.TypeData) is [_, PublicEventActor.Key, "live", "live item", "live"],
                    "the live waiter received the exact outside Event even when generic starts were closed");

                for (var index = 0; index < 2; index++)
                    Check((await ingress.SendAsync(scope, new Contract.Target.Start(new(model.Type, "live-waiter", "fixture")),
                        $"ambiguous-{index}", Contract.Kinds.Start, cancellationToken: token)).Outcome == Contract.AdmissionOutcome.Accepted,
                        "the ambiguous request fixture has two admitted actors");
                await using (var db = open())
                {
                    var matching = db.Subscriptions.Where(item => item.Key == scope.Tenant + "_" + PublicEventActor.Key && item.Wait == "live");
                    while (await matching.CountAsync(token) != 2) await Task.Delay(25, token);
                    var ambiguous = await RequestAsync(PublicEventActor.Key, "ambiguous", "unused", singleWait: true);
                    Check(ambiguous is { Error: "missing", Actor: null } && await matching.CountAsync(token) == 2,
                        "a request cannot select one of several live waits or consume any of them");
                }
            }

            if (provider == "postgres")
            {
                await using var source = open();
                var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(source.Database.GetConnectionString()).Options;
                await RequireRefusalAsync<StoreFormatException>(() => InstallAsync(model.Type, !protectedStarts));
                await RequireRefusalAsync<StoreFormatException>(() => InstallAsync("different-actor", protectedStarts));
                KernelDb WrongMode() => Context(model.Type, !protectedStarts);
                await RequireRefusalAsync<StoreFormatException>(() =>
                    PostgresPreviewHosting.OpenFoundationAsync(WrongMode, model.Type, cancellationToken: token));
                var standalone = await PostgresPreviewHosting.OpenFoundationAsync(open, model.Type, cancellationToken: token);
                var standaloneSend = await standalone.SendAsync(scope, new Contract.Target.Event("standalone"), "standalone-event",
                    "ignored", cancellationToken: token);
                Check(standaloneSend is { Outcome: Contract.AdmissionOutcome.Accepted, Publication.EventId: "standalone-event" },
                    "standalone PostgreSQL ingress supports public Event publication with the exact installed binding");

                async Task InstallAsync(string actorType, bool protectsStarts)
                {
                    await using var db = Context(actorType, protectsStarts);
                    await PostgresRootAdmission.InstallAsync(db, token);
                }

                KernelDb Context(string actorType, bool protectsStarts) => shipped
                    ? PostgresPreviewHosting.CreateShippedContext(options, actorType, protectsStarts)
                    : PostgresPreviewHosting.CreatePublicEventHostQualificationContext(options, actorType, protectsStarts);
            }
            else
            {
                await RequireRefusalAsync<StoreFormatException>(() => InstallAsync(model.Type, !protectedStarts));
                await RequireRefusalAsync<StoreFormatException>(() => InstallAsync("different-actor", protectedStarts));
                if (protectedStarts)
                {
                    var wrongRequests = SqliteEmbeddedHosting.CreateRequests(path, "reopened", model.Type,
                        qualificationFormat: shipped ? null : StoreFormat.RootPublicEventHostQualification);
                    await RequireRefusalAsync<StoreFormatException>(() =>
                        SqliteEmbeddedHosting.OpenFoundationWithRequestsAsync(path, model.Type, wrongRequests, token));
                }

                Task InstallAsync(string actorType, bool protectsStarts) => shipped
                    ? SqliteEmbeddedHosting.InstallShippedAsync(path, actorType, protectsStarts, token)
                    : SqliteEmbeddedFoundation.ForPublicEventHostQualification(path, "reopened", actorType,
                        protectsStarts ? (_, _) => ValueTask.FromResult(true) : null).InstallShippedAsync(token);
            }

            await using var resumed = await restart(token);
            var following = await ingress.SendAsync(scope, new Contract.Target.Event("after-reopen"), "outside", "ignored",
                cancellationToken: token);
            Check(following is { Outcome: Contract.AdmissionOutcome.Accepted, Publication.EventId: "outside" },
                "the exact owner reopens without changing public publication authority");
            if (shipped)
            {
                Check(following.Publication?.Status == Contract.PublicationStatus.Pending, "the shipped outside broadcast has its own pending owner ticket");
                Contract.Admission replay;
                do
                {
                    await Task.Delay(25, token);
                    replay = await ingress.SendAsync(scope, new Contract.Target.Event("after-reopen"), "outside", "ignored", cancellationToken: token);
                } while (replay.Publication is { Status: Contract.PublicationStatus.Pending });
                Check(replay is { Outcome: Contract.AdmissionOutcome.Duplicate, Publication.Status: Contract.PublicationStatus.Matched } &&
                    replay.Publication.Incarnation == following.Publication!.Incarnation,
                    "the shipped owner matches the same admitted outside publication");
            }
            return 0;

            async Task<Contract.Reply> RequestAsync(string key, string id, string item, object? callerAmbient = null, bool singleWait = false)
            {
                await using var db = open();
                var now = provider == "postgres" ? await RootAdmissionStatements.For(db).ReadClockAsync(db, token)
                    : await SqliteRootAdmission.ReadClockAsync(db, token);
                return await ingress.RequestAsync(scope, new Contract.Target.Event(key) { SingleWait = singleWait }, id, Contract.Kinds.Event, item, null,
                    new(callerAmbient, now + 6000), token);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class EventReplyObserver(IReplyTransport edge, Action<Reply>? observe = null) : IReplyTransport
    {
        public void Send(string node, Reply reply)
        {
            observe?.Invoke(reply);
            edge.Send(node, reply);
        }
    }

    private static async Task RequireRefusalAsync<TException>(Func<Task> work) where TException : Exception
    {
        try { await work(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
}
