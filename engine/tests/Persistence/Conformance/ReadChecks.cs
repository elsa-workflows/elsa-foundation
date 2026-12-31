using System.Text.Json;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;
using static Elsa.Actors.Persistence.Conformance.Context;

namespace Elsa.Workflows.Engine.Persistence.Conformance;

/// <summary>
/// What an <see cref="IReadStore"/> must do for the rules that use it. The cases run those rules on workflows that ran on the same store. The
/// checks of the hosts (engine/tests/Model/Checks) cover long histories, broken journal entries, and the record of who read a value.
/// </summary>
internal static class ReadChecks
{
    private const string Tenant = HostSide.OutboxTenant;
    private static readonly BoundScope Scope = ContractScopes.Bind(Tenant), Other = ContractScopes.Bind("other");

    internal static IReadOnlyList<Case> Cases { get; } =
    [
        New("a workflow is seen as its last commit left it, until it is deleted", OneWorkflow),
        New("an accepted start is listed until the first turn of its workflow", PendingStarts),
        New("the list goes through the workflows of a tenant in each order", Lists),
        New("the list selects workflows by what they are", Filters),
        New("a parked workflow gets its place in the list by its end once it ended", ParkedThenEnded),
        New("the journal is read in the order of the commits", Journal),
        New("the inbox shows the messages that wait", Inbox),
        New("a parked workflow shows the messages that it keeps", ParkedInbox),
        New("the playback shows the first outcome of each activity", Playback),
        New("the output of a workflow is there once it ended", Output),
        New("a recorded value can be read until it is erased or its time is over", RecordedValues),
        New("a read sees one moment while the workflow goes on", OneMoment),
        New("a read does not wait for the work that writes", ReadBesideWrite),
    ];

    private static Case New(string name, Func<TestHost, Task> body) => TestHost.Case("reads: " + name, body);

    private static async Task OneWorkflow(TestHost host)
    {
        var reads = await host.OpenReadsAsync();
        var started = await host.StartAsync("order");
        var run = started.Actor!.Value;
        That(await reads.GetAsync(Scope, run) is null && await reads.ReadCommittedStateAsync(Scope, run) is null &&
            await host.Reads.ReadStatusAsync(Tenant, run.Id, default) is null, "a workflow was there before its first turn");
        var fingerprint = await host.Reads.ReadStartFingerprintAsync(Tenant, run.Id, default);
        That(fingerprint is not null, "the start left no fingerprint");

        await host.TellAsync(started, "1", TestWorkflow.Write);
        Equal(new CommittedActorCheckpoint("d", "\"1\"", ActorStatus.Running, Parked: false), await reads.ReadCommittedStateAsync(Scope, run), "the checkpoint");
        That(await reads.GetAsync(Scope, run) is { Header: { Type: HostSide.Workflow, TypeData: "d", Status: ActorStatus.Running, EndedAt: null } header, Park: null } &&
            header.Ref == run, "the view of the running workflow");
        That(!await reads.HasCommittedRetirementAsync(Scope, run), "a running workflow was reported as deleted");

        That(await reads.GetAsync(Other, run) is null && await reads.ReadCommittedStateAsync(Other, run) is null &&
            await host.Reads.ReadStatusAsync(Other.Tenant, run.Id, default) is null &&
            await host.Reads.ReadStartFingerprintAsync(Other.Tenant, run.Id, default) is null, "another tenant saw the workflow");

        await host.TellAsync(started, "stop", TestWorkflow.End);
        That(await reads.GetAsync(Scope, run) is { Header: { Status: ActorStatus.Finished, EndedAt: > 0 } }, "the view of the ended workflow");
        await host.DeleteAsync(started);
        That(await reads.GetAsync(Scope, run) is null && await reads.ReadCommittedStateAsync(Scope, run) is null &&
            await reads.ReadSequencedJournalAsync(Scope, run, 0, null, 10) is null, "the deleted workflow was still there");
        Equal(ActorStatus.Finished, await host.Reads.ReadStatusAsync(Tenant, run.Id, default), "the last status of the deleted workflow");
        Equal(fingerprint, await host.Reads.ReadStartFingerprintAsync(Tenant, run.Id, default), "the fingerprint of the deleted workflow");
        That(await reads.HasCommittedRetirementAsync(Scope, run), "the deletion was not reported");
        That(!await reads.HasCommittedRetirementAsync(Other, run), "another tenant heard of the deletion");
    }

    private static async Task PendingStarts(TestHost host)
    {
        var reads = await host.OpenReadsAsync();
        var running = await host.StartAsync("running");
        That((await PendingAsync(Scope)).SequenceEqual([running.Actor!.Value.Id]), "the start was not listed before its first turn");
        await host.TellAsync(running, "1", TestWorkflow.Write);
        That((await PendingAsync(Scope)).Count == 0, "the start was still listed after its first turn");

        var accepted = new List<string>();
        for (var i = 0; i < 5; i++) accepted.Add((await host.StartAsync(i.ToString())).Actor!.Value.Id);
        var other = await host.StartAsync("other", tenant: Other.Tenant);
        That((await PendingAsync(Scope)).SequenceEqual(accepted.Order(StringComparer.Ordinal)), "the accepted starts were not listed in the order of their references");
        That((await PendingAsync(Other)).SequenceEqual([other.Actor!.Value.Id]), "another tenant did not see its own start alone");

        async Task<List<string>> PendingAsync(BoundScope scope)
        {
            const int limit = 2;
            var found = new List<string>();
            IReadOnlyList<PendingRootStartHeader> page;
            do
            {
                page = await reads.ReadPendingStartsAsync(scope, found.LastOrDefault(), limit, default);
                That(page.All(start => start is { Type: HostSide.Workflow, TypeData: "d" }), "a start did not say which workflow it is for");
                found.AddRange(page.Select(start => start.Reference));
            } while (page.Count == limit);
            return found;
        }
    }

    private static async Task Lists(TestHost host)
    {
        var runs = new List<ActorRef>();
        for (var i = 0; i < 5; i++)
        {
            runs.Add((await host.EndAsync(i.ToString())).Actor!.Value);
            await Task.Delay(5);
        }
        await host.EndAsync("other", tenant: Other.Tenant);

        await ListedAsync(ActorListOrder.OldestFirst, runs);
        await ListedAsync(ActorListOrder.NewestFirst, runs.AsEnumerable().Reverse());
        await ListedAsync(ActorListOrder.Reference, runs.OrderBy(run => run.Id, StringComparer.Ordinal));

        async Task ListedAsync(ActorListOrder order, IEnumerable<ActorRef> expected)
        {
            var reads = await host.OpenReadsAsync();
            var listed = await AllAsync(from => reads.ListAsync(Scope, new(Order: order), from));
            Equal(string.Join(' ', expected), string.Join(' ', listed.Select(view => view.Header.Ref)), $"the list by {order}");
        }
    }

    private static async Task Filters(TestHost host)
    {
        var running = await host.StartAsync("running");
        await host.TellAsync(running, "red", TestWorkflow.Label);
        var blue = await host.StartAsync("blue");
        await host.TellAsync(blue, "blue", TestWorkflow.Label);
        await Task.Delay(5);
        var ended = await host.EndAsync("ended");
        await Task.Delay(5);
        var parked = await host.StartAsync("parked");
        await ParkAsync(host, parked);

        var endedAt = (await (await host.OpenReadsAsync()).GetAsync(Scope, ended.Actor!.Value))!.Header.EndedAt;
        await SelectsAsync(new(), running, blue, ended, parked);
        await SelectsAsync(new(Type: "another"));
        await SelectsAsync(new(Status: ActorStatus.Finished), ended);
        await SelectsAsync(new(Labels: new Dictionary<string, string> { ["color"] = "red" }), running);
        await SelectsAsync(new(Labels: new Dictionary<string, string> { ["color"] = "green" }));
        await SelectsAsync(new(Parked: true), parked);
        await SelectsAsync(new(Parked: false), running, blue, ended);
        await SelectsAsync(new(From: endedAt, To: endedAt), ended);
        await SelectsAsync(new(To: endedAt - 1), running, blue);

        async Task SelectsAsync(ActorQuery query, params Admission[] expected)
        {
            var reads = await host.OpenReadsAsync();
            var listed = await AllAsync(from => reads.ListAsync(Scope, query, from));
            Equal(string.Join(' ', expected.Select(run => run.Actor!.Value.Id).Order(StringComparer.Ordinal)), string.Join(' ', listed.Select(view => view.Header.Ref.Id)),
                $"the workflows of {query}");
        }
    }

    private static async Task ParkedThenEnded(TestHost host)
    {
        var started = await host.StartAsync("order");
        await host.TellAsync(started, "1", TestWorkflow.Write);
        await Task.Delay(5);
        await ParkAsync(host, started);
        var parked = await ListedAsync();
        That(parked is { Header: { Status: ActorStatus.Faulted, EndedAt: null }, Park: { } park } && parked.ListedAt < park.At, "a parked workflow was listed as one that ended");

        host.Workflows.Fails = false;
        await host.CommandAsync(started, "retry", Elsa.Actors.Core.Kinds.Recover, parked.Selection, retry: true);
        await host.RunUntilAsync(() => host.ReceivedBy(started).Any(message => message.Kind == TestWorkflow.Fail));
        await host.TellAsync(started, "stop", TestWorkflow.End);
        var ended = await ListedAsync();
        That(ended is { Header: { Status: ActorStatus.Finished, EndedAt: { } at }, Park: null } && ended.ListedAt == at && at >= parked.Park!.At, "the workflow was not listed by its end");

        async Task<ActorView> ListedAsync() => (await (await host.OpenReadsAsync()).ListAsync(Scope, new())).Items.Single();
    }

    private static async Task Journal(TestHost host)
    {
        var started = await host.StartAsync("order");
        for (var i = 1; i <= 5; i++) await host.TellAsync(started, i.ToString(), TestWorkflow.Write);
        var (reads, run) = (await host.OpenReadsAsync(), started.Actor!.Value);

        PageToken? last = null;
        var entries = new List<JournalEntry>();
        while (await reads.TailAsync(Scope, run, last) is { Items: { Count: > 0 } items } page)
        {
            That(items.Count <= 2, "a page was too long");
            entries.AddRange(items);
            last = page.Next;
        }
        Equal("1 2 3 4 5", Written(entries.Select(entry => entry.Entry)), "what the journal says");
        await host.TellAsync(started, "6", TestWorkflow.Write);
        Equal("6", Written((await reads.TailAsync(Scope, run, last)).Items.Select(entry => entry.Entry)), "what a later read adds");
        Equal(0, (await reads.TailAsync(Other, run)).Items.Count, "what another tenant reads");

        var all = (await reads.ReadSequencedJournalAsync(Scope, run, 0, null, 100))!;
        Equal(all.UpperSequence, all.Items[^1].Sequence, "the newest entry");
        var middle = all.Items[all.Items.Count / 2].Sequence;
        var (before, after) = ((await reads.ReadSequencedJournalAsync(Scope, run, 0, middle, 100))!, (await reads.ReadSequencedJournalAsync(Scope, run, middle, null, 100))!);
        Equal(string.Join(' ', all.Items.Select(item => item.Sequence)), string.Join(' ', before.Items.Concat(after.Items).Select(item => item.Sequence)),
            "both halves of the journal");
        Equal(all.Items[0].Sequence, (await reads.ReadSequencedJournalAsync(Scope, run, 0, null, 1))!.Items.Single().Sequence, "a page of one entry");
    }

    private static async Task Inbox(TestHost host)
    {
        var started = await host.StartAsync("order");
        await host.TellAsync(started, "first", "note");
        for (var i = 1; i <= 5; i++) await host.SendAsync(started, i.ToString());

        var (reads, run) = (await host.OpenReadsAsync(), started.Actor!.Value);
        var waiting = await AllAsync(from => reads.InboxAsync(Scope, run, from));
        Equal("1 2 3 4 5", string.Join(' ', waiting.Select(message => message.Id)), "the messages that wait");
        That(waiting.All(message => message is { Kind: "note", State: DeliveryState.Pending, Attempts: 0, Size: > 0 }), "a message does not wait for its first attempt");
        Equal(5, waiting.Select(message => message.Handle).Distinct().Count(), "handles");
        Equal(0, (await reads.InboxAsync(Other, run)).Items.Count, "what another tenant sees");
        await host.TellAsync(started, "last", "note");
        Equal(0, (await reads.InboxAsync(Scope, run)).Items.Count, "messages after the workflow took them");
    }

    private static async Task ParkedInbox(TestHost host)
    {
        var started = await host.StartAsync("order");
        await host.TellAsync(started, "first", "note");
        That(await (await host.OpenReadsAsync()).GetAsync(Scope, started.Actor!.Value) is { Selection: { } running } &&
            await ReadAsync(running) is null, "a running workflow showed what a parked one keeps");
        await ParkAsync(host, started);

        var parked = (await (await host.OpenReadsAsync()).GetAsync(Scope, started.Actor!.Value))!;
        That(parked is { Header.Status: ActorStatus.Faulted, Park: not null }, "the view of the parked workflow");
        That((await (await host.OpenReadsAsync()).ReadCommittedStateAsync(Scope, started.Actor!.Value))!.Parked, "the checkpoint of the parked workflow");
        await host.SendAsync(started, "later 1");
        await host.SendAsync(started, "later 2");
        await host.RunUntilAsync(async () => await ReadAsync(parked.Selection!, 10) is { Items.Count: 3 });
        That(await ReadAsync(parked.Selection!, 10) is { Items: [{ Kind: TestWorkflow.Fail, State: DeliveryState.Consumed }, { State: DeliveryState.Arrived }, _] },
            "the message that parked the workflow, before those that came later");

        var page = (await ReadAsync(parked.Selection!))!;
        That(await ReadAsync(parked.Selection!, from: page.Next) is { Items.Count: 1, Next: null }, "the second page");
        await host.SendAsync(started, "later 3");
        await host.RunUntilAsync(async () => await ReadAsync(parked.Selection!, 10) is { Items.Count: 4 });
        That(await ReadAsync(parked.Selection!, from: page.Next) is null, "a page went on after the parked workflow had changed");

        var reads = await host.OpenReadsAsync();
        That(await reads.CanRecoverAsync(Scope, started.Actor!.Value, parked.Selection!, RecoverMode.Retry), "the failed delivery cannot be tried again");
        That(!await reads.CanRecoverAsync(Other, started.Actor!.Value, parked.Selection!, RecoverMode.Retry), "another tenant can have it tried again");
        That(!await reads.CanRecoverAsync(Scope, started.Actor!.Value, parked.Selection!, RecoverMode.Resume), "a workflow without a state can go on from it");
        host.Workflows.Fails = false;
        await host.CommandAsync(started, "retry", Elsa.Actors.Core.Kinds.Recover, parked.Selection, retry: true);
        await host.RunUntilAsync(() => host.ReceivedBy(started).Any(message => message.Kind == TestWorkflow.Fail));
        That(!await reads.CanRecoverAsync(Scope, started.Actor!.Value, parked.Selection!, RecoverMode.Retry), "the delivery can be tried again after it succeeded");
        That(await ReadAsync(parked.Selection!) is null, "the workflow still showed what it kept");

        host.Workflows.Fails = true;
        await host.TellAsync(started, "saved", TestWorkflow.Write);
        await ParkAsync(host, started, "poison again");
        var again = (await reads.GetAsync(Scope, started.Actor!.Value))!;
        That(await reads.CanRecoverAsync(Scope, started.Actor!.Value, again.Selection!, RecoverMode.Resume), "a workflow with a state cannot go on from it");

        async Task<Page<ParkInboxEntry>?> ReadAsync(string selection, int pageSize = 2, PageToken? from = null) =>
            await (await host.OpenReadsAsync(pageSize)).ReadParkInboxAsync(Scope, started.Actor!.Value, selection, from);
    }

    private static async Task Playback(TestHost host)
    {
        var started = await host.StartAsync("order");
        foreach (var (id, activity) in new[] { ("1", "a"), ("2", "b"), ("3", "a"), ("4", "c") })
            await host.TellAsync(started, id, TestWorkflow.Step, activity);
        var (reads, run) = (await host.OpenReadsAsync(), started.Actor!.Value);
        var all = (await reads.ReadPlaybackAsync(Scope, run, new(10, null, null, null), default))!;
        Equal((ActorPlaybackAvailability.Available, 3L), (all.Availability, all.Count ?? 0), "the playback");
        Equal("a b c", string.Join(' ', all.Items.Select(ActivityOf)), "the activities");
        Equal((null, "b"), (all.Items[0].PreviousActivity, all.Items[0].NextActivity), "the neighbours of the first activity");
        var page = (await reads.ReadPlaybackAsync(Scope, run, new(1, all.Items[1].Position, null, null), default))!;
        Equal("b", string.Join(' ', page.Items.Select(ActivityOf)), "the activity at the second position");
        That(await reads.ReadPlaybackAsync(Other, run, new(10, null, null, null), default) is null, "another tenant saw the playback");

        static string ActivityOf(ActorPlaybackEntry entry) => JsonDocument.Parse(entry.Observation).RootElement.GetProperty("Frame").GetString()!;
    }

    private static async Task Output(TestHost host)
    {
        var ended = (await host.EndAsync("order")).Actor!.Value;
        var reads = await host.OpenReadsAsync();
        await host.RunUntilAsync(async () => await reads.GetAsync(Scope, ended) is { Header.EndedAt: not null });
        var at = (await reads.GetAsync(Scope, ended))!.Header.EndedAt!.Value;
        That(await reads.ReadTerminalOutputAsync(Scope, ended, at, includeValues: true) is { Names: """["total"]""", Values: { } values } &&
            JsonDocument.Parse(values).RootElement.GetProperty("total").GetInt32() == 1, "the output with its values");
        That(await reads.ReadTerminalOutputAsync(Scope, ended, at, includeValues: false) is { Names: """["total"]""", Values: null }, "the output without its values");
        That(await reads.ReadTerminalOutputAsync(Scope, ended, at + 1, includeValues: true) is null, "the output of another end");
        That(await reads.ReadTerminalOutputAsync(Other, ended, at, includeValues: true) is null, "another tenant saw the output");
    }

    private static async Task RecordedValues(TestHost host)
    {
        var started = await host.StartAsync("order");
        await host.TellAsync(started, "kept", TestWorkflow.Value);
        await host.TellAsync(started, "erased", TestWorkflow.Value);
        await host.TellAsync(started, "short", TestWorkflow.ShortValue);
        await Task.Delay(20);
        var (reads, run) = (await host.OpenReadsAsync(), started.Actor!.Value);

        await ListsAsync("kept Recorded, erased Recorded, short Expired");
        var values = await reads.ListRecordedValuesAsync(Scope, run, TestWorkflow.Recorder);
        That(await ReadAsync(values[0]) is { Status: ActorRecordedValueStatus.Recorded, Payload: { } payload } && payload.AsSpan().SequenceEqual("\"kept\""u8), "the value that is kept");
        That(await ReadAsync(values[0], activity: "another") is null && await ReadAsync(values[0], tenant: Other) is null, "somebody else's value was found");
        That(await ReadAsync(values[2]) is { Status: ActorRecordedValueStatus.Expired, Payload: null }, "a value whose time is over");

        That(!await reads.EraseRecordedValueAsync(Other, run, TestWorkflow.Recorder, values[1].Revision, values[1].Ordinal), "another tenant erased a value");
        That(await reads.EraseRecordedValueAsync(Scope, run, TestWorkflow.Recorder, values[1].Revision, values[1].Ordinal), "the value to erase was not found");
        That(await ReadAsync(values[1]) is { Status: ActorRecordedValueStatus.Erased, Payload: null }, "a value that was erased");

        Equal(0, await reads.ExpireRecordedValuesAsync(Other), "expired values of another tenant");
        Equal(1, await reads.ExpireRecordedValuesAsync(Scope), "expired values");
        Equal(0, await reads.ExpireRecordedValuesAsync(Scope), "expired values that are left");
        await ListsAsync("kept Recorded, erased Erased, short Expired");

        async Task ListsAsync(string expected) => Equal(expected, string.Join(", ", (await reads.ListRecordedValuesAsync(Scope, run, TestWorkflow.Recorder))
            .Select(value => $"{value.Key} {value.Status}")), "the recorded values");

        async Task<ActorRecordedValuePayload?> ReadAsync(ActorRecordedValue value, string activity = TestWorkflow.Recorder, BoundScope? tenant = null) =>
            await reads.ReadRecordedValueAsync(tenant ?? Scope, run, activity, value.Revision, value.Ordinal, "ada", "request");
    }

    private static async Task OneMoment(TestHost host)
    {
        var started = await host.StartAsync("order");
        await host.TellAsync(started, "0", TestWorkflow.Write);
        var (reads, run) = (await host.OpenReadsAsync(pageSize: 1000), started.Actor!.Value);
        var goesOn = Task.Run(async () =>
        {
            for (var i = 1; i <= 40; i++) await host.TellAsync(started, i.ToString(), TestWorkflow.Write);
        });
        do
        {
            var journal = await reads.TailAsync(Scope, run);
            Equal(journal.JournalHeadRevision, journal.Items[^1].Revision, "the newest entry of a journal whose head is at that revision");
        } while (!goesOn.IsCompleted);
        await goesOn;
    }

    private static async Task ReadBesideWrite(TestHost host)
    {
        var started = await host.StartAsync("order");
        await host.TellAsync(started, "kept", TestWorkflow.Value);
        var (reads, run) = (await host.OpenReadsAsync(), started.Actor!.Value);
        var value = (await reads.ListRecordedValuesAsync(Scope, run, TestWorkflow.Recorder)).Single();
        var key = new RecordedValueKey(Tenant, run.Id, TestWorkflow.Recorder, value.Revision, value.Ordinal);
        await host.Store.RunAsync(async (transaction, token) =>
        {
            await transaction.HoldRecordedValueAsync(key, token);
            await transaction.EraseRecordedValueAsync(key, token);
            var seen = await Task.Run(() => reads.ListRecordedValuesAsync(Scope, run, TestWorkflow.Recorder, token).AsTask(), token).WaitAsync(TimeSpan.FromSeconds(5), token);
            Equal(ActorRecordedValueStatus.Recorded, seen.Single().Status, "a value while somebody erases it");
            return true;
        }, default);
        Equal(ActorRecordedValueStatus.Erased, (await reads.ListRecordedValuesAsync(Scope, run, TestWorkflow.Recorder)).Single().Status, "the value afterwards");
    }

    private static async Task ParkAsync(TestHost host, Admission workflow, string id = "poison")
    {
        await host.SendAsync(workflow, id, TestWorkflow.Fail);
        await host.RunUntilAsync(async () => (await host.ReadAsync(workflow))?.Park is not null);
    }

    private static async Task<List<T>> AllAsync<T>(Func<PageToken?, ValueTask<Page<T>>> read)
    {
        var (all, next) = (new List<T>(), default(PageToken?));
        do
        {
            var page = await read(next);
            That(page.Items.Count <= 2, "a page was too long");
            all.AddRange(page.Items);
            next = page.Next;
        } while (next is not null);
        return all;
    }

    private static string Written(IEnumerable<string> entries) => string.Join(' ', entries.Select(entry => JsonDocument.Parse(entry).RootElement)
        .Where(entry => entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("Wrote", out _)).Select(entry => entry.GetProperty("Wrote").GetString()));
}
