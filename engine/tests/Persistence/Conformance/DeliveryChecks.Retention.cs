using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Actors;
using static Elsa.Workflows.Engine.Persistence.Conformance.Context;
using InstanceStatus = Elsa.Workflows.Engine.Durable.InstanceStatus;
using Kinds = Elsa.Workflows.Engine.Durable.Kinds;
using StoreFormatException = Elsa.Workflows.Engine.Durable.StoreFormatException;

namespace Elsa.Workflows.Engine.Persistence.Conformance;

internal static partial class DeliveryChecks
{
    private static readonly BoundScope Scope = ContractScopes.Bind(Tenant);
    private static readonly ActorRetentionWindows DeleteFinished = new(Finished: TimeSpan.Zero);

    private static RootRetention Retention(TestHost host) => new(host.Store, HostSide.Workflow);

    private static async Task ConcurrentPolicies(TestHost host)
    {
        for (var revision = 0; revision < 3; revision++)
        {
            var changes = await Task.WhenAll(Enumerable.Range(1, 8).Select(days =>
                Retention(host).TryApplyRetentionPolicyAsync(Scope, revision, new(Finished: TimeSpan.FromDays(10 * revision + days)), 0).AsTask()));
            var applied = changes.Where(change => change.Outcome == ActorRetentionPolicyChangeOutcome.Applied).ToArray();
            Equal(1, applied.Length, $"changes of revision {revision} that applied");
            Equal(7, changes.Count(change => change.Outcome == ActorRetentionPolicyChangeOutcome.Stale), "changes that came too late");
            Equal(revision + 1, applied[0].Current.Revision, "the revision of the policy");
            Equal(applied[0].Current, await Retention(host).ReadRetentionPolicyAsync(Scope), "the policy");
        }
        Equal(new(0, new()), await Retention(host).ReadRetentionPolicyAsync(ContractScopes.Bind("other")), "the policy of another tenant");
    }

    private static async Task ForeignPolicy(TestHost host)
    {
        await Retention(host).TryApplyRetentionPolicyAsync(Scope, 0, new(Finished: TimeSpan.FromDays(1)), 0);
        await host.Store.RunAsync(async (transaction, token) =>
        {
            var policy = (await transaction.FindRetentionPolicyAsync(Tenant, hold: false, token))!;
            await transaction.WriteRetentionPolicyAsync(Tenant, policy with { FinishedTicks = 0 }, token);
            return true;
        }, default);
        var refused = false;
        try { await Retention(host).DeleteExpiredAsync(Scope, host.Workflows, 10); }
        catch (StoreFormatException) { refused = true; }
        That(refused, "a sweep used the policy");
    }

    private static async Task HeldPolicy(TestHost host)
    {
        await Retention(host).TryApplyRetentionPolicyAsync(Scope, 0, new(Finished: TimeSpan.FromDays(1)), 0);
        Task<ActorRetentionPolicyChange>? change = null;
        await host.Store.RunAsync(async (transaction, token) =>
        {
            await transaction.FindRetentionPolicyAsync(Tenant, hold: true, token);
            change ??= Task.Run(() => Retention(host).TryApplyRetentionPolicyAsync(Scope, 1, new(), 0).AsTask(), token);
            await Task.WhenAny(change, Task.Delay(300, token));
            That(!change.IsCompleted, "the policy changed under the sweep");
            return true;
        }, default);
        Equal(ActorRetentionPolicyChangeOutcome.Applied, (await change!).Outcome, "the change after the sweep");
    }

    private static async Task NewlyExpired(TestHost host)
    {
        await host.EndAsync("1");
        await host.EndAsync("2");
        await host.EndAsync("other", tenant: "other");
        await host.StartAsync("running");
        var parked = await host.StartAsync("parked");
        await host.SendAsync(parked, "1", TestWorkflow.Fail);
        await host.RunUntilAsync(async () => (await host.ReadAsync(parked))?.Park is not null);

        var everything = new ActorRetentionWindows(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero);
        var refused = await Retention(host).TryApplyRetentionPolicyAsync(Scope, 0, everything, 1);
        Equal((ActorRetentionPolicyChangeOutcome.OverLimit, 2L), (refused.Outcome, refused.Quote.NewlyEligible), "a change that deletes more than its limit");
        var applied = await Retention(host).TryApplyRetentionPolicyAsync(Scope, 0, everything, 1, refused.Confirmation);
        Equal((ActorRetentionPolicyChangeOutcome.Applied, 2L), (applied.Outcome, applied.Quote.NewlyEligible), "the change once it is confirmed");
        Equal(0, await host.Store.RunAsync((transaction, token) => transaction.CountEndedAsync(Tenant, HostSide.Schedule, InstanceStatus.Finished, null, long.MaxValue, token),
            default, readOnly: true), "ended schedules");

        await host.Store.RunAsync(async (transaction, token) =>
        {
            var ended = await transaction.ReadEndedAsync(Tenant, InstanceStatus.Finished, long.MaxValue, null, 10, token);
            Equal(2, ended.Count, "ended workflows");
            var last = ended[^1].EndedAt;
            Equal(ended.Count(run => run.EndedAt == last), await transaction.CountEndedAsync(Tenant, HostSide.Workflow, InstanceStatus.Finished, last - 1, last, token),
                "workflows that ended in the last moment");
            Equal(0, await transaction.CountEndedAsync(Tenant, HostSide.Workflow, InstanceStatus.Finished, last, long.MaxValue, token), "workflows that ended later");
            return true;
        }, default, readOnly: true);
    }

    private static async Task Sweep(TestHost host)
    {
        var ended = new List<Admission>();
        for (var n = 0; n < 5; n++) ended.Add(await host.EndAsync("run " + n));
        host.Workflows.Protected = ended[1].Actor;
        var running = await host.StartAsync("running");
        await host.RunUntilAsync(async () => await host.ReadAsync(running) is not null);
        Equal(new(0, 0, null), await Retention(host).DeleteExpiredAsync(Scope, host.Workflows, 2), "a sweep without a policy");
        await Retention(host).TryApplyRetentionPolicyAsync(Scope, 0, DeleteFinished, long.MaxValue);

        var inOrder = await host.Store.RunAsync((transaction, token) => transaction.ReadEndedAsync(Tenant, InstanceStatus.Finished, long.MaxValue, null, 10, token), default, readOnly: true);
        That(inOrder.SequenceEqual(inOrder.OrderBy(run => run.EndedAt).ThenBy(run => run.Reference, StringComparer.Ordinal)), "the ended workflows came out of order");
        ActorRetentionCursor? from = null;
        for (var seen = 2; seen <= 6; seen += 2)
        {
            var page = await Retention(host).DeleteExpiredAsync(Scope, host.Workflows, 2, from);
            var expected = inOrder.Take(seen).Skip(seen - 2).ToArray();
            Equal(expected.Count(run => run.Reference != host.Workflows.Protected?.Id), page.Deleted, "deleted workflows of the page");
            Equal(expected.Length == 2 ? new(expected[1].EndedAt, expected[1].Reference) : null, page.Next, "where the next page begins");
            from = page.Next;
        }
        foreach (var workflow in ended)
            Equal(workflow.Actor == host.Workflows.Protected, await host.ReadAsync(workflow) is not null, "whether an ended workflow is left");
        That(await host.ReadAsync(running) is not null, "the sweep deleted a workflow that runs");
    }

    private static async Task ConcurrentSweeps(TestHost host)
    {
        for (var n = 0; n < 6; n++) await host.EndAsync("run " + n);
        await Retention(host).TryApplyRetentionPolicyAsync(Scope, 0, DeleteFinished, long.MaxValue);
        var sweeps = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Retention(host).DeleteExpiredAsync(Scope, host.Workflows, 10).AsTask())));
        // A sweep leaves out what another one holds.
        var rest = await Retention(host).DeleteExpiredAsync(Scope, host.Workflows, 10);
        Equal(6, sweeps.Sum(sweep => sweep.Deleted) + rest.Deleted, "deleted workflows");
    }

    private static async Task WorkAfterRead(TestHost host)
    {
        var ended = await host.EndAsync("order");
        var seen = await host.Store.RunAsync(async (transaction, token) =>
        {
            var expired = await transaction.ReadEndedAsync(Tenant, InstanceStatus.Finished, long.MaxValue, null, 10, token);
            var idle = new Dictionary<string, long>();
            await foreach (var run in transaction.ReadIdleAsync(Tenant, expired.Select(run => run.Actor), token)) idle.Add(run.Actor, run.Revision);
            return idle;
        }, default, readOnly: true);
        Equal(1, seen.Count, "workflows without work");
        Task<int> DeleteAsync(Dictionary<string, long> runs) => host.Store.RunAsync((transaction, token) => transaction.DeleteIdleAsync(Tenant, runs, token), default);

        Equal(0, await DeleteAsync(seen.ToDictionary(run => run.Key, run => run.Value - 1)), "deleted workflows that have changed since");
        var terminal = (await host.ReadAsync(ended))!.Terminal!;
        var selection = await host.SelectAsync((cursor, tenant, reference) => RootSelection.SealTerminal(cursor, tenant, reference, terminal.Revision, terminal.At), ended);
        await host.CommandAsync(ended, "delete", Kinds.Delete, selection);
        Equal(0, await DeleteAsync(seen), "deleted workflows that got a message since");
        await host.RunUntilAsync(async () => await host.ReadAsync(ended) is null);
    }
}
