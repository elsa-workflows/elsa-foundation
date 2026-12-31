using System.Collections.Concurrent;
using System.Text.Json;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Elsa.Workflows.Engine.Testing;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;
using Control = Elsa.Workflows.Engine.Core.ScheduleControlKind;
using Outcome = Elsa.Workflows.Engine.Core.ScheduleControlOutcome;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class RootScheduleControlChecks
{
    internal static async Task<int> RunAsync(bool server)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var directory = server ? null : Directory.CreateTempSubdirectory("root-schedule-controls-");
        try
        {
            await RunCoreAsync(server, directory?.FullName, timeout.Token);
            return 0;
        }
        finally { directory?.Delete(recursive: true); }
    }

    private static async Task RunCoreAsync(bool server, string? directory, CancellationToken token)
    {
        const string node = "schedule-controls-owner";
        const string definition = "workflow-with-schedule";
        const string key = "schedule:workflow-with-schedule:timer";
        const string raceKey = "schedule:workflow-with-schedule:race";
        var scope = EmbeddedActorTenant.Bind(ContractScopes.LongestTenant("schedule-fixture"));
        var path = directory is null ? null : Path.Combine(directory, "actors.db");
        var options = new DbContextOptionsBuilder<EngineDb>();
        var sqlite = path is null ? null : new SqliteEmbeddedFoundation(path, node, Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.ActorType);
        if (server)
        {
            options.UseServer(ServerDatabase.Connection);
            await using var db = Open();
            Require(await ServerDatabase.IsEmptyAsync(db, token), "the qualification database is empty");
            await ProductStore.PrepareAsync(Open, token, partitions: 2);
        }
        else
        {
            options.UseSqlite(new SqliteConnectionStringBuilder { DataSource = path!, Pooling = false }.ConnectionString);
            await sqlite!.InstallAsync(token);
        }


        ActorCore.IActorType primary = new HeldEventActor();
        var acceptor = new RecordingAcceptor();
        var schedule = new ScheduleActor(null, acceptor);
        var writes = sqlite?.BindScheduleControls(schedule.Type) ?? ServerHosting.BindScheduleControls(Open, schedule.Type);
        var requests = server ? ServerHosting.CreateRequests(Open, node, primary.Type) : null;
        var foundation = server ? await ServerHosting.OpenFoundationAsync(Open, primary.Type, requests, cancellationToken: token) : null;
        ActorCore.IIngress ingress = foundation is null ? await sqlite!.OpenIngressAsync(token) : foundation;
        ActorCore.IActorReads reads = foundation is null ? sqlite!.CreateReads() : foundation;
        await ProductStore.BindScheduleOwnerAsync(Open, schedule.Type, token);
        Require(await Apply(3, Control.Stop) is { Outcome: Outcome.Applied, Actor: null }, "Stop before first Set persists without a root");
        Require(await Apply(3, Control.Stop) is { Outcome: Outcome.Duplicate, Actor: null }, "identical Stop retries the unbound receipt");
        Require(await Apply(2, Control.Set, Header(2, "too-old")) is { Outcome: Outcome.Stale, Actor: null },
            "a delayed Set cannot resurrect an earlier stopped schedule");
        Require(await Apply(3, Control.Set, Header(3, "same-revision")) is { Outcome: Outcome.Conflict, Actor: null },
            "a different operation cannot reuse the current revision");
        await using (var db = Open())
            Require(!await db.Messages.AnyAsync(token), "Stop before the first Set and its stale replays enqueue nothing");

        var firstHeader = Header(4, "first");
        var first = await Apply(4, Control.Set, firstHeader);
        Require(first is { Outcome: Outcome.Applied, Actor: not null }, "a newer Set atomically creates the schedule and control watermark");
        var reference = first.Actor!.Value;
        await CheckMismatchedBirthAsync(missing: true);
        await CheckMismatchedBirthAsync(missing: false);
        Require(await Apply(4, Control.Set, firstHeader) == new Contract.ScheduleControlResult(Outcome.Duplicate, reference),
            "identical Set bytes replay the exact root");
        Require(await Apply(4, Control.Set, firstHeader + " ") == new Contract.ScheduleControlResult(Outcome.Conflict, reference),
            "different bytes at the same revision are a conflict even with the same parsed header");
        try
        {
            await Apply(5, Control.Set, Header(6, "wrong-revision"));
            throw new InvalidOperationException("The writer accepted a header at an unrelated revision.");
        }
        catch (ArgumentException) { Console.WriteLine("ok mismatched header revision is rejected before writing"); }
        var contenders = await Task.WhenAll(
            Apply(1, Control.Set, Header(1, "race-a", "PT1H"), raceKey).AsTask(),
            Apply(1, Control.Set, Header(1, "race-b", "PT1H"), raceKey).AsTask());
        Require(contenders.Count(result => result.Outcome == Outcome.Applied) == 1 &&
            contenders.Count(result => result.Outcome == Outcome.Conflict) == 1 && contenders[0].Actor == contenders[1].Actor,
            "simultaneous different Set bytes share one watermark and one creator");

        IHostedService owner = sqlite is not null
            ? sqlite.CreateHostedService(primary, Escalate, auxiliaryActor: schedule)
                .WithJobs(scope.Tenant, primary, schedule)
            : new ServerHostedService(Open, node, primary, Escalate, requests: requests, auxiliaryActor: schedule)
                .WithJobs(scope.Tenant, primary, schedule);
        await using var lifetime = (IAsyncDisposable)owner;
        await owner.StartAsync(token);
        var started = await ingress.SendAsync(scope, new ActorCore.Target.Start(new(primary.Type, "{}")),
            "schedule-store-held-start", ActorCore.Kinds.Start, cancellationToken: token);
        Require(started is { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: not null }, "the store admits the primary actor");
        await UntilAsync(async () =>
        {
            await using var db = Open();
            return await db.Subscriptions.AnyAsync(subscription => subscription.Wait == HeldEventActor.WaitName, token);
        });
        var now = server ? await requests!.ReadClockAsync(token) : await sqlite!.ReadClockAsync(token);
        var reply = await ingress.RequestAsync(scope, new ActorCore.Target.Event(HeldEventActor.EventKey) { SingleWait = true },
            "schedule-store-held-event", ActorCore.Kinds.Event, null, null,
            new ActorCore.RequestOptions(null, now + 5000), token);
        Require(reply is { Channel: PendingRequest.Response, Error: null } && reply.Item?.ToString() == "accepted" && reply.Actor == started.Actor,
            $"the store replies to a public held event (channel {reply.Channel}, error {reply.Error}, status {reply.Status}, item {reply.Item})");
        await UntilAsync(() => Task.FromResult(acceptor.Offers.Any(offer => offer.Schedule == reference && offer.Authority == "first")));
        Require(await Apply(5, Control.Set, Header(5, "second")) == new Contract.ScheduleControlResult(Outcome.Applied, reference),
            "authenticated Set enqueues to the exact existing auxiliary root");
        var raw = await ingress.SendAsync(scope, new ActorCore.Target.Ref(reference), "outside-schedule-set",
            ScheduleActor.SetKind, Header(100, "untrusted"), cancellationToken: token);
        Require(raw.Outcome == ActorCore.AdmissionOutcome.Accepted, "ordinary ingress can only enqueue an untrusted envelope");
        await UntilAsync(() => Task.FromResult(acceptor.Offers.Any(offer => offer.Schedule == reference && offer.Authority == "second")));

        Require(await Apply(7, Control.Stop) == new Contract.ScheduleControlResult(Outcome.Applied, reference) &&
            await Apply(6, Control.Set, Header(6, "delayed")) == new Contract.ScheduleControlResult(Outcome.Stale, reference) &&
            await Apply(7, Control.Stop) == new Contract.ScheduleControlResult(Outcome.Duplicate, reference),
            "authenticated Stop advances one receipt and fences delayed updates");
        await UntilAsync(StoppedAsync);
        Require(await reads.GetAsync(scope, reference, token) is { Header.TypeData: var saved } &&
            JsonSerializer.Deserialize<ScheduleHeader>(saved) is { Revision: 5, Authority: "second" } &&
            !acceptor.Offers.Any(offer => offer.Authority is "untrusted" or "delayed"),
            "the real schedule actor stops and preserves its trusted header despite the ordinary lookalike");

        Require(await Apply(8, Control.Set, Header(8, "rearmed")) == new Contract.ScheduleControlResult(Outcome.Applied, reference),
            "a later Set re-arms the same stopped root");
        await UntilAsync(() => Task.FromResult(acceptor.Offers.Any(offer => offer.Schedule == reference && offer.Authority == "rearmed")));
        Require(await Apply(9, Control.Stop) == new Contract.ScheduleControlResult(Outcome.Applied, reference),
            "the restored schedule still accepts a newer authenticated Stop");
        await UntilAsync(StoppedAsync);
        await owner.StopAsync(token);
        Require((owner as SqliteEmbeddedHostedService)?.LastError is null && (owner as ServerHostedService)?.LastError is null,
            "the installed owner drains both actor types cleanly");

        ValueTask<Contract.ScheduleControlResult> Apply(long revision, Control kind, string? header = null, string scheduleKey = key) =>
            writes.ApplyScheduleControlAsync(scope, definition, scheduleKey, revision, kind, header, token);

        EngineDb Open() => server
            ? ServerHosting.CreateContext(options.Options, Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.ActorType)
            : new EngineDb(options.Options);

        // The schedule still exists in both cases. Losing the left join would make a missing birth look like a new schedule.
        async Task CheckMismatchedBirthAsync(bool missing)
        {
            await using var db = Open();
            var before = await db.Messages.CountAsync(token);
            var birthReference = missing ? new string('0', 64) : reference.Id;
            var birthTenant = missing ? scope.Tenant : "other";
            Require(await ChangeBirthAsync(reference.Id, birthReference, birthTenant) == 1, "the fixture changes one schedule birth");
            try
            {
                var root = await new DeliveryStore(Open).RunAsync((store, ct) =>
                    new DeliveryTransaction(store).FindScheduleAsync(scope.Tenant, key, ct), token, readOnly: true);
                Require(root?.Reference == reference.Id && (missing
                    ? root is { BirthTenant: null, BirthActor: null, BirthPartition: null, BirthCreation: null, BirthCreator: null }
                    : root.BirthTenant == birthTenant), "the inventory distinguishes a missing birth from another tenant's birth");
                try
                {
                    await Apply(5, Control.Stop);
                    throw new InvalidOperationException("The schedule accepted a control without its own birth.");
                }
                catch (StoreFormatException) { }
                Require(await db.Messages.CountAsync(token) == before, "the refused control adds no message");
            }
            finally
            {
                await ChangeBirthAsync(birthReference, reference.Id, scope.Tenant);
            }
            Require(await Apply(4, Control.Set, firstHeader) == new Contract.ScheduleControlResult(Outcome.Duplicate, reference),
                "the refused control leaves the previous watermark intact");

            Task<int> ChangeBirthAsync(string from, string to, string tenant) => db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "elsa_engine_root" SET "Reference" = {to}, "Tenant" = {tenant} WHERE "Reference" = {from}
                """, token);
        }

        async Task<bool> StoppedAsync()
        {
            await using var db = Open();
            return await db.Database.SqlQuery<bool>($"""
                SELECT NOT EXISTS(SELECT 1 FROM "elsa_engine_message" m JOIN "elsa_engine_root" b ON b."Actor" = m."Target"
                    WHERE b."Tenant" = {scope.Tenant} AND b."Reference" = {reference.Id}
                    AND m."Kind" IN ({ScheduleActor.FireKind}, {ScheduleActor.SetKind}, {ScheduleActor.StopKind}) AND NOT m."Done") AS "Value"
                """).SingleAsync(token);
        }

        async Task UntilAsync(Func<Task<bool>> reached)
        {
            while (!await reached())
            {
                if (((owner as SqliteEmbeddedHostedService)?.LastError ?? (owner as ServerHostedService)?.LastError) is { } fault)
                    throw new InvalidOperationException("The shared schedule owner faulted.", fault);
                await Task.Delay(25, token);
            }
        }
    }

    private static string Header(long revision, string authority, string interval = "PT1S") =>
        JsonSerializer.Serialize(new ScheduleHeader(new(RecurringSchedule.Interval, interval), "unused", revision) { Authority = authority });

    private static void Escalate(string reason) => throw new InvalidOperationException(reason);

    private static void Require(bool result, string description)
    {
        if (!result) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }

    private sealed class HeldEventActor : ActorCore.IActorType
    {
        internal const string EventKey = "schedule-store-event";
        internal const string WaitName = "schedule-store-held-wait";
        public string Type => Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.ActorType;
        public bool Withholds(ActorCore.ActorHeader header) => false;

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken cancellationToken)
        {
            foreach (var message in turn.Inbox)
            {
                if (message.Kind == ActorCore.Kinds.Start)
                {
                    turn.State = "{}";
                    turn.Subscribe(EventKey, WaitName);
                }
                else if (message.Event is not null)
                    turn.Emit(PendingRequest.Response, "accepted");
            }
            return ValueTask.CompletedTask;
        }

        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken cancellationToken) =>
            ValueTask.FromException<object?>(new InvalidOperationException("The primary fixture actor has no background jobs."));
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => new([], [], []);
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
    }

    private sealed class RecordingAcceptor : IScheduleOccurrenceAcceptor
    {
        internal ConcurrentQueue<ScheduleOccurrence> Offers { get; } = new();

        public ValueTask<bool> TryAcceptAsync(ScheduleOccurrence occurrence, CancellationToken cancellationToken)
        {
            Offers.Enqueue(occurrence);
            return ValueTask.FromResult(true);
        }
    }
}
