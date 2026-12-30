using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Testing;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Actors.Nodes;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class ServerChildWorkflowChecks
{
    internal static async Task<int> RunAsync(bool protectBirths = false)
    {
        // Alone it takes under a minute. On MySQL, beside two other checks on a CI machine, it takes about three.
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var token = deadline.Token;
        const string node = "child-workflow-check";
        const string creatorFaultChild = "creator-fault-child";
        var options = new DbContextOptionsBuilder<EngineDb>().UseServer(
            ServerDatabase.Connection).Options;
        EngineDb Open() => ServerHosting.CreateContext(options, Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.ActorType);
        await using (var empty = Open())
            Check(await ServerDatabase.IsEmptyAsync(empty, token), "the fixture is empty");

        var store = new ComposedStore(Open);
        await ProductStore.PrepareAsync(Open, token, Defaults.ServerPartitions);

        var aliases = new WorkflowRegistry()
            .Add(Wf.Workflow("child", TestWf.Sequence("child-sequence", TestWf.Node<Gate>("gate"),
                Wf.SetOutput("return", "child-value", "from-child"))))
            .Add(Wf.Workflow("parent", TestWf.Flowchart("chart",
                [TestWf.Dispatch("dispatch", "child", wait: true),
                 Wf.Set("use-child", "result", Binding.Result("dispatch", "Output.child-value"))],
                [new Connection("dispatch", "use-child", "Completed")])))
            .Add(Wf.Workflow("cancel-parent",
                TestWf.Parallel("race", 1, TestWf.Dispatch("dispatch", "child", wait: true), TestWf.Node<Gate>("win"))))
            .Add(Wf.Workflow("cascade-parent", TestWf.Parallel("cascade", null,
                TestWf.Dispatch("left", "child", wait: true), TestWf.Dispatch("right", "child", wait: true))))
            .Add(Wf.Workflow("nested-parent", TestWf.Dispatch("dispatch", "parent", wait: true)))
            .Add(Wf.Workflow("creator-fault-parent", TestWf.Dispatch("dispatch", creatorFaultChild, wait: true)))
            .Add(Wf.Workflow(creatorFaultChild, Wf.SetOutput("finish", "child-value", "unused")))
            .Add(Wf.Workflow("job-parent", TestWf.Dispatch("dispatch", "job-child", wait: true)))
            .Add(Wf.Workflow("job-child", TestWf.Http("fetch", "https://partner.example/stuck", timeout: TimeSpan.FromMinutes(2))))
            .Add(Wf.Workflow("bulk-parent", TestWf.Node<Gate>("wait")))
            .Add(Wf.Workflow("detached-parent", TestWf.Dispatch("dispatch", "detached-child", wait: false)))
            .Add(Wf.Workflow("detached-child", TestWf.Node<Gate>("wait")));
        NativeChildOutcomeChecks.AddTo(aliases);
        NativeTerminalJobRecallChecks.AddTo(aliases);
        NativeLeafCancelChecks.AddTo(aliases);
        NativeChildSettlementCancelChecks.AddTo(aliases);
        var partner = new BlockingPartner();
        using var http = new HttpClient(partner);
        var actor = new ChildFixtureActor(new Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor([new NativeExecutionModel(aliases,
            new NativeOptions { Http = new NativeHttpOptions { Client = http } })]), creatorFaultChild);
        var scope = EmbeddedActorTenant.Bind("workflow-children");
        var protection = protectBirths ? new ChildBirthProtectionChecks(Open, scope) : null;
        var foundation = await ServerHosting.OpenFoundationWithOperatorsAsync(Open, actor.Type,
            (bound, _, kind) => ReferenceEquals(bound, scope) && kind == ActorCore.Kinds.Recover,
            ServerHosting.CreateRequests(Open, node, actor.Type), cancellationToken: token);
        await using var service = StartService(node, foundation.Requests);
        await using var db = Open();
        await service.StartAsync(token);
        await CheckCreatorParkAsync();
        var result = await foundation.SendAsync(scope, new ActorCore.Target.Start(
            Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.Start(NativeExecutionModel.Start("parent"))), "parent-1", ActorCore.Kinds.Start, cancellationToken: token);
        Check(result.Outcome == ActorCore.AdmissionOutcome.Accepted && result.Actor is not null, "the authored parent was admitted");
        var reference = result.Actor!.Value;
        var waiting = await WaitForAsync(reference, image => image.Children is not null, service);
        string? childRef;
        while ((childRef = await db.Database.SqlQuery<string>($"""
            SELECT "Reference" AS "Value" FROM "elsa_engine_actor"
            WHERE "Parent" = {waiting.Actor.Id} AND "Tenant" = {scope.Tenant}
            """).SingleOrDefaultAsync(token)) is null)
        {
            if (service.LastError is { } failure) throw new InvalidOperationException("The owner failed.", failure);
            await Task.Delay(15, token);
        }
        var childReference = new ActorCore.ActorRef(childRef);
        var child = await WaitForAsync(childReference, image => image.Status == InstanceStatus.Running, service);
        Check(waiting.Revision == 1 && child.Revision == 1 && child.Parent == waiting.Actor.Id,
            "the parent waits at its committed first revision and the child has its own committed identity");
        Check(await foundation.GetAsync(scope, childReference, token) is { Header.Parent: { } parentReference } &&
            parentReference == reference && (await foundation.ListAsync(scope, new(), cancellationToken: token)).Items
                .Any(item => item.Header.Ref == childReference && item.Header.Parent == reference),
            "point and list reads expose the tenant-bound exact parent reference");
        var parentPlans = new ParentReferenceReadChecks.Observation(server: true);
        var plannedOptions = new DbContextOptionsBuilder<EngineDb>().UseServer(
            ServerDatabase.Connection).AddInterceptors(parentPlans).Options;
        var parentProbe = new ComposedStore(() => ServerHosting.CreateContext(plannedOptions,
            Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.ActorType));
        await ParentReferenceReadChecks.VerifyAsync(server: true, parentProbe, parentPlans, scope.Tenant, childReference.Id,
            reference.Id, Check, token);
        Check(await foundation.GetAsync(ContractScopes.Bind("other-tenant"), childReference, token) is null,
            "another tenant cannot see the exact child reference");
        var birth = await ChildBirthProofChecks.ReadBirthAsync(Open, scope, reference, childReference, 1, token);
        if (protection is not null)
            Check(await protection.MatchesBirthAsync(childReference, birth, token),
                "the protector authenticated the exact child and creator before the parent's first checkpoint");
        var attemptsBeforePark = protection?.Attempts(childReference);
        var abandoned = await ChildBirthProofChecks.PlanAbsentAsync(Open, birth, long.MaxValue, long.MaxValue, token);
        Check(birth.Reference == childReference &&
            await birth.ConfirmAsync(Open, scope, token) == FoundationChildBirthProof.Unresolved &&
            await abandoned.ConfirmAsync(Open, scope, token) == FoundationChildBirthProof.Unresolved,
            "a live child and an absent issuance from a still-eligible parent both retain their pins");
        var leafCancel = await NativeLeafCancelChecks.StartAsync(Open, scope, foundation, foundation, token);
        // The settlement shape starts two children in one turn, which the protected lane reserves for its own batch.
        var settlementCancel = protection is null
            ? await NativeChildSettlementCancelChecks.StartAsync(Open, scope, foundation, foundation, token) : null;
        var terminalRecall = await NativeTerminalJobRecallChecks.VerifyFirstOwnerAsync(Open, scope, foundation, foundation, token);
        await service.StopAsync(token);

        const string nextNode = "child-workflow-successor";
        var nextFoundation = await ServerHosting.OpenFoundationWithOperatorsAsync(Open, actor.Type,
            (bound, target, kind) => ReferenceEquals(bound, scope) &&
                (kind is ActorCore.Kinds.Terminate or ActorCore.Kinds.Delete || target == childReference && kind == ActorCore.Kinds.Recover),
            ServerHosting.CreateRequests(Open, nextNode, actor.Type), cancellationToken: token);
        await using var successor = StartService(nextNode, nextFoundation.Requests);
        await successor.StartAsync(token);
        try
        {
            await NativeTerminalJobRecallChecks.VerifyReopenAsync(Open, scope, nextFoundation, nextFoundation, terminalRecall, token);
            await NativeChildOutcomeChecks.VerifyAsync(Open, scope, nextFoundation, nextFoundation, token);
            await NativeLeafCancelChecks.VerifyAsync(Open, scope, nextFoundation, nextFoundation, leafCancel, token);
            if (settlementCancel is not null)
                await NativeChildSettlementCancelChecks.VerifyAsync(Open, scope, nextFoundation, nextFoundation, settlementCancel, token);
            Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(childReference), "arm-child-fault", ChildFixtureActor.ArmFault,
                cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted, "the successor admitted the child's timer trigger");
            var parkedChild = await WaitForAsync(childReference, image => image.ParkAt is not null, successor);
            var awaitingAfterPark = await WaitForAsync(reference, image => image.Revision > 1, successor);
            Check(parkedChild.Revision == 3 && awaitingAfterPark is { Status: InstanceStatus.Running, Revision: 2, Children: not null },
                "the child's S6 timer opens Park and its non-final notice commits without resuming Dispatch");
            if (protection is not null)
                Check(protection.Attempts(childReference) == attemptsBeforePark, "Park creates no new protection for the existing child birth");
            Check(await abandoned.ConfirmAsync(Open, scope, token) == FoundationChildBirthProof.IssuanceFencedAbsent &&
                await birth.ConfirmAsync(Open, scope, token) == FoundationChildBirthProof.Unresolved,
                "a replacement epoch proves exact absence without releasing a committed parked child");
            var displaced = await ChildBirthProofChecks.PlanAbsentAsync(Open, birth, 3, long.MaxValue - 1, token, atCurrentEpoch: true);
            Check(await displaced.ConfirmAsync(Open, scope, token) == FoundationChildBirthProof.Unresolved,
                "the replacement epoch can still commit its next exact parent revision");
            var parked = (await nextFoundation.GetAsync(scope, childReference, token))!;
            Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(childReference), "recover-child", ActorCore.Kinds.Recover,
                Json.Write(new ActorCore.OperatorCommand(parked.Selection)), cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted,
                "selected Recover is admitted for the exact child Park");
            await WaitForAsync(childReference, image => image.Status == InstanceStatus.Running && image.Revision == 4, successor);
            var release = await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(childReference), "release-1",
                NativeKinds.Resume, Gate.Open("gate"), cancellationToken: token);
            Check(release.Outcome == ActorCore.AdmissionOutcome.Accepted, "the successor accepted a signal to the exact child reference");
            var parent = await WaitForAsync(reference, image => image.Status != InstanceStatus.Running, successor);
            Check(parent.Status == InstanceStatus.Finished && parent.Revision == 3, "the parent's child continuation committed once");
            var state = Json.Read<NativeState>(parent.State!);
            Check(state.Variables.GetValueOrDefault("result")?.GetValue<string>() == "from-child",
                "the child's output reached the authored Flowchart continuation");
            Check(await store.ReadFirstRootAsync(scope.Tenant, childRef, token) is { Status: InstanceStatus.Finished, Revision: 5 } &&
                parent.Children is null, "the child finished once and the parent removed it from the live registry");
            Check(!await db.Messages.AnyAsync(message => !message.Done, token), "the creator and notice are consumed");
            Check(await ChildBirthProofChecks.ReadEpochAsync(Open, displaced, token) == displaced.Fence().Epoch &&
                await displaced.ConfirmAsync(Open, scope, token) == FoundationChildBirthProof.IssuanceFencedAbsent &&
                await birth.ConfirmAsync(Open, scope, token) == FoundationChildBirthProof.Unresolved,
                "the committed parent checkpoint disarms the absent issue in the same epoch; child finish alone does not release");
            var endedChild = (await nextFoundation.GetAsync(scope, childReference, token))!;
            Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(childReference), "delete-child", ActorCore.Kinds.Delete,
                Json.Write(new ActorCore.OperatorCommand(endedChild.Selection)), cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted,
                "the exact terminal selection admits attached child retirement");
            while (await nextFoundation.GetAsync(scope, childReference, token) is not null) await Task.Delay(15, token);
            Check(await nextFoundation.GetAsync(scope, reference, token) is { Header.Status: ActorCore.ActorStatus.Finished },
                "retiring the attached child preserves the parent's committed continuation");
            Check(await birth.ConfirmAsync(Open, scope, token) == FoundationChildBirthProof.BirthRetired &&
                await ChildBirthProofChecks.InvalidFingerprint(birth).ConfirmAsync(Open, scope, token) == FoundationChildBirthProof.Unresolved &&
                await ChildBirthProofChecks.InvalidSignature(birth).ConfirmAsync(Open, scope, token) == FoundationChildBirthProof.Unresolved &&
                await birth.ConfirmAsync(Open, ContractScopes.Bind("other-tenant"), token) == FoundationChildBirthProof.Unresolved,
                "only the exact committed and retired birth authorizes release");
            var cancellation = await nextFoundation.SendAsync(scope, new ActorCore.Target.Start(
                Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.Start(NativeExecutionModel.Start("cancel-parent"))), "cancel-parent-1", ActorCore.Kinds.Start,
                cancellationToken: token);
            var cancelParent = cancellation.Actor!.Value;
            var inRace = await WaitForAsync(cancelParent, image => image.Children is not null, successor);
            string? cancelChild;
            while ((cancelChild = await db.Database.SqlQuery<string>($"""
                SELECT "Reference" AS "Value" FROM "elsa_engine_actor" WHERE "Parent" = {inRace.Actor.Id}
                """).SingleOrDefaultAsync(token)) is null) await Task.Delay(15, token);
            Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(cancelParent), "cancel-dispatch", NativeKinds.Resume,
                Gate.Open("win"), cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted,
                "the other branch wins the parent's authored race");
            var cancelledChild = await WaitForAsync(new(cancelChild), image => image.Status == InstanceStatus.Cancelled, successor);
            var afterCancel = await WaitForAsync(cancelParent, image => image.Children is null, successor);
            Check(await db.Database.SqlQuery<int>($"""
                SELECT CAST(count(*) AS integer) AS "Value" FROM "elsa_engine_message" WHERE "Target" = {afterCancel.Actor.Id} AND "Kind" = {ChildWitness.ChildFinished} AND NOT "Done"
                """).SingleAsync(token) == 0, "an ended parent settles each final notice in the commit that removes its child");
            Check(cancelledChild.Revision == 2 && afterCancel.Revision == 2 && afterCancel.Status == InstanceStatus.Finished,
                "the losing Dispatch cancels its exact child and the ended parent settles the final notice without a new model turn");

            var endedParent = (await nextFoundation.GetAsync(scope, cancelParent, token))!;
            Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(cancelParent), "delete-cancel-parent", ActorCore.Kinds.Delete,
                Json.Write(new ActorCore.OperatorCommand(endedParent.Selection)), cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted,
                "the deletion of a parent whose last child ended after it is admitted");
            while (!await db.Messages.AnyAsync(message => message.Target == afterCancel.Actor.Id && message.Kind == ActorCore.Kinds.Delete && message.Done, token))
            {
                if (successor.LastError is { } failure) throw new InvalidOperationException("The owner failed.", failure);
                await Task.Delay(15, token);
            }
            Check(await nextFoundation.GetAsync(scope, cancelParent, token) is null, "the owner knows that the last child has ended, and deletes the parent");

            await CheckParkedAttachedTerminationAsync("authored", fromParent: true);
            await CheckParkedAttachedTerminationAsync("selected", fromParent: false);

            var cascadeAdmitted = await nextFoundation.SendAsync(scope, new ActorCore.Target.Start(
                Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.Start(NativeExecutionModel.Start("cascade-parent"))), "cascade-parent-1", ActorCore.Kinds.Start,
                cancellationToken: token);
            var cascadeReference = cascadeAdmitted.Actor!.Value;
            var cascadeParent = await WaitForAsync(cascadeReference, image => CommitObservations.Children(image.Children).Count == 2, successor);
            List<string> children;
            do
            {
                children = await db.Database.SqlQuery<string>($"""
                    SELECT "Reference" AS "Value" FROM "elsa_engine_actor" WHERE "Parent" = {cascadeParent.Actor.Id}
                    """).ToListAsync(token);
                if (children.Count != 2) await Task.Delay(15, token);
            } while (children.Count != 2);
            var parkedCascadeChild = new ActorCore.ActorRef(children[0]);
            Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(parkedCascadeChild), "park-for-cascade", ChildFixtureActor.Fault,
                cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted, "the cascade fixture admits a fault on an attached child");
            await WaitForAsync(parkedCascadeChild, image => image.ParkAt is not null, successor);
            await WaitForAsync(cascadeReference, image => image.Revision == cascadeParent.Revision + 1, successor);
            await CheckEndAndDeleteIsRefusedAsync(cascadeReference, "a parent with running children");
            await CheckEndAndDeleteIsRefusedAsync(new(children[1]), "a running child");
            var selected = (await nextFoundation.GetAsync(scope, cascadeReference, token))!.Selection;
            Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(cascadeReference), "terminate-parent", ActorCore.Kinds.Terminate,
                Json.Write(new ActorCore.OperatorCommand(selected)), cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted,
                "the operator terminates the exact parent while both children are waiting");
            var terminated = await WaitForAsync(cascadeReference, image => image.Status == InstanceStatus.Cancelled, successor);
            foreach (var childToCancel in children)
                await WaitForAsync(new(childToCancel), image => image is { Status: InstanceStatus.Cancelled, ParkAt: null }, successor);
            Check(terminated.Children is null, "the committed parent Terminate cascades to both exact children, including the parked child");
            var bulkAdmitted = await nextFoundation.SendAsync(scope, new ActorCore.Target.Start(
                Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.Start(NativeExecutionModel.Start("bulk-parent"))), "bulk-parent-1", ActorCore.Kinds.Start,
                cancellationToken: token);
            var bulkParent = bulkAdmitted.Actor!.Value;
            await WaitForAsync(bulkParent, image => image.Status == InstanceStatus.Running, successor);
            Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(bulkParent), "spawn-and-terminate", ChildFixtureActor.SpawnAndTerminate,
                cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted, "a parent starts a child and ends it in the same turn");
            await WaitForAsync(bulkParent, image => image is { Revision: > 2, Children: null }, successor);
            await CheckOnlyChildEndedAsync(db, bulkParent, token);
            Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(bulkParent), "bulk-spawn", ChildFixtureActor.Spawn,
                cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted, "the bounded cascade fixture starts one registry larger than a page");
            var registry = await WaitForAsync(bulkParent, image => CommitObservations.Children(image.Children).Count > ChildWitness.CascadePageLimit, successor);
            var last = CommitObservations.Children(registry.Children)[^1].Id;
            var lastReference = await db.Database.SqlQuery<string>($"""
                SELECT "Reference" AS "Value" FROM "elsa_engine_root" WHERE "Actor" = {last}
                """).SingleAsync(token);
            var bulkSelection = (await nextFoundation.GetAsync(scope, bulkParent, token))!.Selection;
            Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(bulkParent), "bulk-terminate", ActorCore.Kinds.Terminate,
                Json.Write(new ActorCore.OperatorCommand(bulkSelection)), cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted,
                "the operator admits the large parent's Terminate");
            await WaitForAsync(new(lastReference), image => image.Status == InstanceStatus.Cancelled, successor);
            Check(!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM "elsa_engine_child_cascade" WHERE "Reference" = {bulkParent.Id}) AS "Value"
                """).SingleAsync(token), "the durable second cascade page reaches its child and clears the ledger");
            if (protection is not null)
            {
                var detached = await nextFoundation.SendAsync(scope, new ActorCore.Target.Start(
                    Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.Start(NativeExecutionModel.Start("detached-parent"))),
                    "detached-parent", ActorCore.Kinds.Start, cancellationToken: token);
                var detachedParent = detached.Actor!.Value;
                var ended = await WaitForAsync(detachedParent, image => image.Status == InstanceStatus.Finished, successor);
                var detachedRef = protection.ForWorkflow("detached-child");
                var detachedChild = await WaitForAsync(detachedRef, image => image.Status == InstanceStatus.Running, successor);
                var detachedBirth = await ChildBirthProofChecks.ReadBirthAsync(Open, scope, detachedParent, detachedRef, ended.Revision, token);
                Check(ended.Revision == 1 && detachedChild.Parent is null && await protection.MatchesBirthAsync(detachedRef, detachedBirth, token),
                    "a detached Native child was protected by its issuing parent checkpoint without an attachment");
                Check(protection.RetriedExactPartial, "a partial pin batch was retried with identical issuance and no Foundation write or birth");
            }
            await successor.StopAsync(token);
            Check(service.LastError is null && successor.LastError is null, "both owners stopped and ran without fault");
        }
        finally { await successor.StopAsync(CancellationToken.None); }

        ServerHostedService StartService(string name, ServerDirectRequests? requests)
        {
            var loop = new LoopOptions { PollInterval = TimeSpan.FromMilliseconds(15) };
            return new ServerHostedService(Open, name, actor, Escalate, loop, requests: requests,
                protectChildBirths: protection is null ? null : protection.ProtectAsync).WithJobs(scope.Tenant, actor);

            static void Escalate(string message) => throw new InvalidOperationException(message);
        }

        async Task CheckCreatorParkAsync()
        {
            var (parent, parkedRef, parkedActor) = await ParkCreatorAsync("terminate");
            Check((await foundation.SendAsync(scope, new ActorCore.Target.Ref(parent), "terminate-faulted-creator",
                ChildFixtureActor.TerminateChild, parkedRef.Id, cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted,
                "the original owner accepts the parent's exact request to terminate the child's Park");
            await WaitForAsync(parkedRef, row => row is { Revision: 2, Status: InstanceStatus.Cancelled, ParkAt: null }, service);
            await WaitForAsync(parent, row => row.Children is null, service);
            Check(!await db.Messages.AnyAsync(row => row.Target == parkedActor && row.InboxScope != InboxKey.OccurrenceScope, token),
                "terminal settlement removes the child's failed start and closes the parent registry");

            (parent, parkedRef, _) = await ParkCreatorAsync("recover");
            var parkedView = await foundation.GetAsync(scope, parkedRef, token);
            Check(parkedView?.Selection is { } selection && await foundation.SendAsync(scope, new ActorCore.Target.Ref(parkedRef),
                "recover-creator", ActorCore.Kinds.Recover, Json.Write(new ActorCore.OperatorCommand(selection)), cancellationToken: token)
                is { Outcome: ActorCore.AdmissionOutcome.Accepted }, "the first owner admits selected Recover for the creator Park");
            var afterRecovery = await WaitForAsync(parkedRef, row => row.Revision == 2, service);
            var refusedRecovery = Json.Write(new { Outcome = "refused", Operation = "recover-creator", Reason = "plan" });
            Check(afterRecovery is { Status: InstanceStatus.Faulted, ParkAt: not null } &&
                await db.Journal.AnyAsync(row => row.Actor == afterRecovery.Actor.Id && row.Revision == 2 &&
                    row.Entries == refusedRecovery, token),
                "a child that failed at its start has no state to go on from without it");
            actor.FailsOnChildEnd = true;
            await RetryAsync(parkedRef);
            await WaitForAsync(parkedRef, row => row is { Status: InstanceStatus.Finished, ParkAt: null }, service);
            await WaitForAsync(parent, row => row is { Status: InstanceStatus.Faulted, ParkAt: not null, Children: not null }, service);
            actor.FailsOnChildEnd = false;
            await RetryAsync(parent);
            await WaitForAsync(parent, row => row is { Status: InstanceStatus.Finished, Children: null }, service);
            Check(true, "a child that failed at its start and a parent that failed on the child's end both finish after a Retry");

            async Task RetryAsync(ActorCore.ActorRef failed)
            {
                var retry = new ActorCore.OperatorCommand((await foundation.GetAsync(scope, failed, token))!.Selection!, ActorCore.RecoverMode.Retry);
                Check(await foundation.SendAsync(scope, new ActorCore.Target.Ref(failed), "retry-" + failed.Id, ActorCore.Kinds.Recover, Json.Write(retry),
                    cancellationToken: token) is { Outcome: ActorCore.AdmissionOutcome.Accepted }, "the workflow can be retried");
            }

            async Task<(ActorCore.ActorRef Parent, ActorCore.ActorRef Child, string Actor)> ParkCreatorAsync(string operation)
            {
                var admitted = await foundation.SendAsync(scope, new ActorCore.Target.Start(
                    Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.Start(NativeExecutionModel.Start("creator-fault-parent"))),
                    operation + "-creator-fault-parent", ActorCore.Kinds.Start, cancellationToken: token);
                Check(admitted is { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: not null }, "the first owner admits the creator-fault parent");
                var target = admitted.Actor!.Value;
                var registered = await WaitForAsync(target, row => row.Children is not null, service);
                var exactChild = CommitObservations.Children(registered.Children).Single();
                ActorCore.ActorRef address = new(await ReferenceAsync(exactChild));
                var parked = await WaitForAsync(address, row => row is { Revision: 1, ParkAt: not null }, service);
                var noticed = await WaitForAsync(target, row => row.Revision == 2, service);
                Check(parked.Parent == registered.Actor.Id && noticed is { Status: InstanceStatus.Running, Children: not null } &&
                    await db.Database.SqlQuery<bool>($"""
                        SELECT EXISTS (SELECT 1 FROM "elsa_engine_message" WHERE "Target" = {parked.Actor.Id}
                            AND "InboxScope" = {StoreProbe.RootSelfScope} AND "Done" AND "KeptBy" = {ParkedOperatorRows.Consumed}) AS "Value"
                        """).SingleAsync(token), "the first child checkpoint keeps the failed start and commits the non-final parent notice");
                var creatorPark = await ChildBirthProofChecks.ReadBirthAsync(Open, scope, target, address, 1, token);
                if (protection is not null)
                    Check(await protection.MatchesBirthAsync(address, creatorPark, token) && protection.Attempts(address) == 1,
                        "creator Park keeps the original exact protection and does not request another");
                Check(await creatorPark.ConfirmAsync(Open, scope, token) == FoundationChildBirthProof.Unresolved,
                    "a child parked at its first creator checkpoint keeps the existing birth pin");
                return (target, address, parked.Actor.Id);
            }
        }

        async Task CheckParkedAttachedTerminationAsync(string lane, bool fromParent)
        {
            var added = await nextFoundation.SendAsync(scope, new ActorCore.Target.Start(
                Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.Start(NativeExecutionModel.Start(fromParent ? "nested-parent" : "job-parent"))),
                lane + "-parent", ActorCore.Kinds.Start, cancellationToken: token);
            var parent = added.Actor!.Value;
            var waitingParent = await WaitForAsync(parent, image => image.Children is not null, successor);
            var childLife = CommitObservations.Children(waitingParent.Children).Single();
            var childId = await ReferenceAsync(childLife);
            var attached = new ActorCore.ActorRef(childId);
            var runningChild = await WaitForAsync(attached, image => image.Status == InstanceStatus.Running &&
                (fromParent ? image.Children is not null : image.Jobs is not null), successor);
            var descendant = fromParent ? await ReferenceAsync(CommitObservations.Children(runningChild.Children).Single()) : null;
            if (descendant is not null)
                await WaitForAsync(new(descendant), image => image.Status == InstanceStatus.Running, successor);
            else await partner.Entered.Task.WaitAsync(token);
            Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(attached), lane + "-park", ChildFixtureActor.Fault,
                cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted, $"the {lane} child fault is admitted");
            var parkedChild = await WaitForAsync(attached, image => image.ParkAt is not null, successor);
            var view = (await nextFoundation.GetAsync(scope, attached, token))!;
            if (fromParent)
            {
                Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(attached), "attached-park-delete", ActorCore.Kinds.Delete,
                    Json.Write(new ActorCore.OperatorCommand(view.Selection)), cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted,
                    "the selected parked Delete reaches the attached child for durable refusal");
                await WaitForAsync(attached, image => image.ParkAt == parkedChild.ParkAt && image.Revision == parkedChild.Revision + 1, successor);
                Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(attached), "attached-park-then-delete", ActorCore.Kinds.Terminate,
                    Json.Write(new ActorCore.OperatorCommand(view.Selection, ThenDelete: true, ExpectedTarget: attached)),
                    cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted,
                    "the selected parked compound reaches the attached child for durable refusal");
                await WaitForAsync(attached, image => image.ParkAt == parkedChild.ParkAt && image.Revision == parkedChild.Revision + 2, successor);
                var refusals = await db.Database.SqlQuery<string>($"""
                    SELECT "Entries" AS "Value" FROM "elsa_engine_journal"
                    WHERE "Actor" = {parkedChild.Actor.Id} AND "Revision" > {parkedChild.Revision} ORDER BY "Revision"
                    """).ToArrayAsync(token);
                Check(refusals.Length == 2 && refusals.All(entry => entry.Contains("\"Reason\":\"outstanding\"", StringComparison.Ordinal)),
                    "unsupported parked Delete and compound leave the exact Park held with durable refusal entries");
                Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(parent), lane + "-terminate", ChildFixtureActor.TerminateChild,
                    childId, cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted,
                    "the exact parent receives an authored request to use the foundation Terminate control");
            }
            else
                Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(attached), lane + "-terminate", ActorCore.Kinds.Terminate,
                    Json.Write(new ActorCore.OperatorCommand(view.Selection)), cancellationToken: token)).Outcome == ActorCore.AdmissionOutcome.Accepted,
                    "the selected Terminate admits an exact parked attached child");
            await WaitForAsync(attached, image => image is { Status: InstanceStatus.Cancelled, ParkAt: null, Jobs: null }, successor);
            await WaitForAsync(parent, image => image.Children is null, successor);
            Check(true, $"the {lane} Terminate closes Park and the committed final notice removes the child from its parent");
            if (descendant is not null)
            {
                await WaitForAsync(new(descendant), image => image.Status == InstanceStatus.Cancelled, successor);
                Check(true, "terminating the parked middle child also cancels its exact live descendant");
            }
            else
            {
                await partner.Cancelled.Task.WaitAsync(token);
                Check(!await db.Messages.AnyAsync(row => row.Target == parkedChild.Actor.Id && row.InboxScope == StoreProbe.RootTimedJobScope, token),
                    "terminating the parked attached child releases its pinned timed job and cancels its entered callback");
            }
        }

        async Task CheckEndAndDeleteIsRefusedAsync(ActorCore.ActorRef target, string what)
        {
            var before = (await store.ReadFirstRootAsync(scope.Tenant, target.Id, token))!;
            var view = (await nextFoundation.GetAsync(scope, target, token))!;
            Check((await nextFoundation.SendAsync(scope, new ActorCore.Target.Ref(target), "end-and-delete-" + target.Id, ActorCore.Kinds.Terminate,
                Json.Write(new ActorCore.OperatorCommand(view.Selection, ThenDelete: true, ExpectedTarget: target)), cancellationToken: token)).Outcome ==
                ActorCore.AdmissionOutcome.Accepted, $"ending and deleting {what} is admitted");
            while (!await db.Messages.AnyAsync(row => row.Target == before.Actor.Id && row.Kind == ActorCore.Kinds.Terminate && row.Done, token))
                await Task.Delay(15, token);
            var partition = StoreBatchRules.AddressPartition(before.Actor.Id)!.Value;
            var journal = await store.ReadJournalOfAsync(partition, before.Actor.Id, after: 0, token);
            Check(await store.ReadFirstRootAsync(scope.Tenant, target.Id, token) is { Status: InstanceStatus.Running } after &&
                after.Revision == before.Revision + 1 && after.Children == before.Children && after.State == before.State &&
                journal[^1].Entries.Contains("\"Reason\":\"outstanding\"", StringComparison.Ordinal),
                $"{what} refuses it once, records why and goes on as before");
        }

        Task<string> ReferenceAsync(CreationAddress life) => db.Database.SqlQuery<string>($"""
            SELECT "Reference" AS "Value" FROM "elsa_engine_root" WHERE "Actor" = {life.Id}
            """).SingleAsync(token);

        async Task<StoreProbe.RootSnapshot> WaitForAsync(ActorCore.ActorRef target, Func<StoreProbe.RootSnapshot, bool> ready, ServerHostedService owner)
        {
            while (true)
            {
                if (await store.ReadFirstRootAsync(scope.Tenant, target.Id, token) is { } image && ready(image)) return image;
                if (owner.LastError is { } failure) throw new InvalidOperationException("The owner failed.", failure);
                await Task.Delay(15, token);
            }
        }
        return 0;
    }

    /// <summary>The child that <paramref name="parent"/> started and ended in one turn got both messages.</summary>
    internal static async Task CheckOnlyChildEndedAsync(EngineDb db, ActorCore.ActorRef parent, CancellationToken token)
    {
        var children = await db.Database.SqlQuery<int>($"""
            SELECT child."Status" AS "Value" FROM "elsa_engine_actor" child JOIN "elsa_engine_actor" parent ON parent."Id" = child."Parent"
            WHERE parent."Reference" = {parent.Id}
            """).ToListAsync(token);
        Check(children is [(int)InstanceStatus.Cancelled], "a child gets the message that its parent sends in the turn that starts it");
    }

    internal sealed class ChildFixtureActor(Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor workflow, string? parkOnStart = null) : ActorCore.IActorType, ActorCore.IActorContributions
    {
        internal const string ArmFault = "arm-child-fault";
        internal const string Fault = "fault-child";
        internal const string Spawn = "bulk-spawn";
        internal const string SpawnAndTerminate = "spawn-and-terminate";
        internal const string TerminateChild = "terminate-child";
        internal const string Finish = "finish-parent";
        internal volatile bool FailsOnChildEnd;
        public string Type => workflow.Type;
        public IReadOnlyList<Type> ContributionTypes => workflow.ContributionTypes;
        public bool Withholds(ActorCore.ActorHeader header) => workflow.Withholds(header);
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => workflow.RestoreWaits(header, state);
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => workflow.ProtectsDeletion(header, state, now);
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => workflow.TerminalGrowth(header, state);
        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken token) => workflow.ExecuteJobAsync(job, token);
        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken token)
        {
            if (parkOnStart is not null && turn.StartSettings is not null &&
                Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.DescribeRun(turn.Header)?.Workflow == parkOnStart)
                throw new InvalidOperationException(Fault);
            if (FailsOnChildEnd && turn.Inbox.Any(message => message.Kind == ActorCore.Kinds.ChildFinished &&
                    Json.Read<ActorCore.ChildFinished>(message.Payload!).Final) ||
                turn.Inbox.Any(message => message.Kind == Fault)) throw new InvalidOperationException(Fault);
            if (turn.Inbox.Any(message => message.Kind == Finish))
            {
                turn.End(ActorCore.ActorStatus.Finished);
                return ValueTask.CompletedTask;
            }
            if (turn.Inbox.Any(message => message.Kind == ArmFault))
            {
                turn.Send(turn.Header.Ref, Fault, dueAt: turn.Now + 50);
                return ValueTask.CompletedTask;
            }
            if (turn.Inbox.FirstOrDefault(message => message.Kind == TerminateChild) is { Payload: { } child })
            {
                turn.Send(new(child), ActorCore.Kinds.Terminate);
                return ValueTask.CompletedTask;
            }
            if (turn.Inbox.Any(message => message.Kind == SpawnAndTerminate))
            {
                turn.Send(turn.Start(Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.Start(NativeExecutionModel.Start("child"))), ActorCore.Kinds.Terminate);
                return ValueTask.CompletedTask;
            }
            if (!turn.Inbox.Any(message => message.Kind == Spawn)) return workflow.TurnAsync(turn, token);
            for (var i = 0; i <= ChildWitness.CascadePageLimit; i++)
                turn.Start(Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.Start(NativeExecutionModel.Start("child")));
            return ValueTask.CompletedTask;
        }
    }

    internal sealed class BlockingPartner : HttpMessageHandler
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            finally { if (cancellationToken.IsCancellationRequested) Cancelled.TrySetResult(); }
            throw new InvalidOperationException("The parked child fixture's request should leave only by cancellation.");
        }
    }

    private static void Check(bool passed, string description)
    {
        if (!passed) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }
}
