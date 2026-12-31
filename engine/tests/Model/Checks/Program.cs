using System.Diagnostics;
using Elsa.Actors.Persistence.Conformance.Jobs;
using Elsa.Actors.Persistence.Conformance.Park;
using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.Model.Migration.SqliteFixture;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.Checks;

// Usage:
//   dotnet ../../engine/tests/Model/Checks/bin/Release/net10.0/Elsa.Workflows.Engine.Model.Checks.dll smoke
//   dotnet ../../engine/tests/Model/Checks/bin/Release/net10.0/Elsa.Workflows.Engine.Model.Checks.dll memory [runs]

WriteLine.Out = null;
if (args is ["playback-writer-parity", var parityProvider and ("sqlite" or "server")])
    return await PlaybackChecks.RunWriterParityAsync(parityProvider == "server");
if (args is ["playback-observations", var observationProvider and ("sqlite" or "server")])
    return await PlaybackChecks.RunAsync(observationProvider == "server");
if (args is ["long-history-reads", var historyProvider and ("sqlite" or "server")])
    return await LongHistoryReadChecks.RunAsync(historyProvider == "server");
if (args is ["terminal-output-encoding", var outputProvider and ("sqlite" or "server")])
    return await TerminalOutputEncodingChecks.RunAsync(outputProvider == "server");
if (args is ["workbench-http-waits", var waitsProvider and ("sqlite" or "postgres"), var waitsWorkbench])
{
    await Elsa.Workbench.Qualification.WorkbenchChecks.RunHttpWaitsAsync(waitsWorkbench, waitsProvider == "postgres");
    return 0;
}
if (args is ["workbench-children", var childrenProvider and ("sqlite" or "postgres"), var childrenWorkbench])
{
    await Elsa.Workbench.Qualification.WorkbenchChecks.RunChildrenAsync(childrenWorkbench, childrenProvider == "postgres");
    return 0;
}
if (args is ["workbench-recorded-values", var recordingProvider and ("sqlite" or "postgres"), var recordingWorkbench])
{
    await Elsa.Workbench.Qualification.WorkbenchChecks.RunRecordedValuesAsync(recordingWorkbench, recordingProvider == "postgres");
    return 0;
}
if (args is ["worker-index-startup", var indexProvider and ("server" or "sqlite")])
    return await WorkerIndexStartupChecks.RunAsync(indexProvider == "server");
if (args is ["migrated-worker-pair", var pairProvider and ("server" or "sqlite")])
    return await MigratedWorkerPairChecks.RunAsync(pairProvider);
if (args is ["migrated-worker-pair-replay", var replayProvider and ("server" or "sqlite"),
    var pairPath, var pairReference])
    return await MigratedWorkerPairChecks.ReplayAsync(replayProvider, pairPath, pairReference);
if (args is ["qualified-inline-root-core"]) return await QualifiedInlineRootCoreChecks.RunAsync();
if (args is ["inline-root-promotion", var inlineProvider and ("server" or "sqlite")])
    return await InlineRootPromotionChecks.RunAsync(inlineProvider == "server");
if (args is ["shipped-schedule-owner-mode", var modeProvider and ("server" or "sqlite"), var mode and ("standalone" or "managed")])
    return await ShippedScheduleOwnerModeChecks.RunAsync(modeProvider == "server", mode == "managed");
if (args is ["root-auxiliary-owner", var auxiliaryProvider and ("server" or "sqlite")])
    return await RootAuxiliaryOwnerChecks.RunAsync(auxiliaryProvider == "server");
if (args is ["root-managed-schedules", var managedProvider and ("server" or "sqlite")])
    return await RootScheduleControlChecks.RunAsync(managedProvider == "server");
if (args is ["root-schedule-lineage", var lineageProvider and ("server" or "sqlite")])
    return await RootScheduleLineageChecks.RunAsync(lineageProvider == "server");
if (args is ["server-live-remote-http"]) return await ServerLiveRemoteHttpChecks.RunAsync();
if (args is ["engine-event-starts", var eventStartProvider and ("server" or "sqlite")])
    return await EngineAuthoredEventChecks.RunStartsAsync(eventStartProvider);
if (args is ["engine-public-event-replies", var replyEventProvider and ("server" or "sqlite")])
    return await EngineAuthoredEventChecks.RunPublicEventRepliesAsync(replyEventProvider);
if (args is ["engine-public-event-remote-reply"])
    return await EngineAuthoredEventChecks.RunRemotePublicEventReplyAsync();
if (args is ["engine-protected-event-remote-observer"])
    return await EngineAuthoredEventChecks.RunRemotePublicEventReplyAsync(protectedObserver: true);
if (args is ["engine-public-event-publications", var publicEventProvider and ("server" or "sqlite")])
    return await EngineAuthoredEventChecks.RunPublicEventPublicationsAsync(publicEventProvider);
if (args is ["engine-public-event-host", var eventHostProvider and ("server" or "sqlite")])
    return await EngineAuthoredEventChecks.RunPublicEventHostAsync(eventHostProvider);
if (args is ["engine-protected-event-observer"])
    return await EngineAuthoredEventChecks.RunPublicEventHostAsync("server", observeReplies: true);
if (args is ["engine-sb7-broadcast", var sb7Provider and ("server" or "sqlite"),
    var sb7Source and ("outside" or "authored")])
    return await EngineAuthoredEventChecks.RunSb7BroadcastAsync(sb7Provider, sb7Source == "authored");
if (args is ["engine-paged-event-publication", var pagedEventProvider and ("server" or "sqlite")])
    return await EngineAuthoredEventChecks.RunPagedEventPublicationAsync(pagedEventProvider);
if (args is ["engine-paged-event-owner-replacement", var replacementProvider and ("server" or "sqlite")])
    return await EngineAuthoredEventChecks.RunPagedEventPublicationAsync(replacementProvider, replaceOwner: true);
if (args is ["engine-paged-event-paused-owner", var pausedProvider and ("server" or "sqlite"), var pausedPath, var pausedBoundary and ("first-page" or "producer")])
    return await EngineAuthoredEventChecks.RunPausedPagedEventOwnerAsync(pausedProvider, pausedPath,
        afterProducer: pausedBoundary == "producer");
if (args is ["engine-paged-protected-authority-snapshot", var snapshotProvider and ("server" or "sqlite")])
    return await EngineAuthoredEventChecks.RunProtectedSnapshotAsync(snapshotProvider);
if (args is ["engine-paged-event-cleanup", var cleanupProvider and ("server" or "sqlite")])
    return await EngineAuthoredEventChecks.RunPagedEventCleanupAsync(cleanupProvider);
if (args is ["engine-paged-authored-event", var pagedAuthoredProvider and ("server" or "sqlite")])
    return await EngineAuthoredEventChecks.RunPagedEventPublicationAsync(pagedAuthoredProvider, authored: true);
if (args is ["engine-paged-authored-park", var pagedParkProvider and ("server" or "sqlite")])
    return await EngineAuthoredEventChecks.RunPagedEventPublicationAsync(pagedParkProvider, parkPublication: true);
if (args is ["engine-paged-authored-dead-letter", var deadLetterProvider and ("server" or "sqlite")])
    return await EngineAuthoredEventChecks.RunPagedAuthoredDeadLettersAsync(deadLetterProvider);
if (args is ["engine-physical-event-pages", var eventPageProvider and ("server" or "sqlite")])
    return await EngineAuthoredEventChecks.RunPagedEventPublicationAsync(eventPageProvider, physicalPages: true);
if (args is ["engine-authored-events", var authoredEventProvider and ("server" or "sqlite")])
    return await EngineAuthoredEventChecks.RunAsync(authoredEventProvider);
if (args is ["engine-http-waits"]) return await EngineHttpWaitChecks.RunAsync();
if (args is ["engine-http-waits", var httpWaitProvider and ("server" or "sqlite")])
    return await EngineHttpWaitChecks.RunAsync(httpWaitProvider);
if (args is ["pg-root-poll-plan"]) return await PostgresRootPollPlanChecks.RunAsync();
if (args is ["pg-playback-plan"]) return await PostgresPlaybackPlanChecks.RunAsync();
if (args is ["root-due-backlog", var backlogProvider and ("server" or "sqlite")])
    return await RootDueBacklogChecks.RunAsync(backlogProvider == "server");
if (args is ["root-admission-pressure", var pressureProvider and ("server" or "sqlite")])
    return await RootAdmissionPressureChecks.RunAsync(pressureProvider == "server");
if (args is ["server-start-brake"]) return await ServerStartBrakeChecks.RunAsync();
if (args is ["server-partition-groups"]) return await ServerPartitionGroupChecks.RunAsync();
if (args is ["sqlite-start-brake"]) return await SqliteStartBrakeChecks.RunAsync();
if (args is ["shipped-delay-recovery", var delayProvider and ("server" or "sqlite")])
    return await ShippedDelayRecoveryChecks.RunAsync(delayProvider == "server");
if (args is ["root-sequenced-journal", var journalProvider and ("server" or "sqlite")])
    return await ShippedDelayRecoveryChecks.RunAsync(journalProvider == "server", sequencedJournal: true);
if (args is ["server-root-operators", "admit"])
    return await ServerRootOperatorChecks.RunAsync(null);
if (args is ["server-root-operators", var defaultOperatorPhase and ("read" or "resume"), var operatorA, var operatorB, var operatorC])
    return await ServerRootOperatorChecks.RunAsync([operatorA, operatorB, operatorC], resume: defaultOperatorPhase == "resume");
if (args is ["sqlite-plan-projection", ..]) return await SqlitePlanFixtureCommand.RunAsync(args);
if (args is ["engine-public-event-failed-delivery", var eventRetryProvider and ("server" or "sqlite"), var eventRecovery and ("resume" or "retry")])
    return await EngineAuthoredEventChecks.RunFailedPublicEventRecoveryAsync(eventRetryProvider, eventRecovery == "retry");
if (args is ["engine-public-event-recover", var recoverEventProvider and ("server" or "sqlite")])
    return await EngineAuthoredEventChecks.RunPublicEventRecoverAsync(recoverEventProvider);
if (args is ["pg-k12-ownership", .. var k12Args])
{
    if (k12Args is [var run, var scenario and ("crash" or "wedge"), var role and ("survivor" or "victim" or "revive"),
        var topology and ("network" or "local")] && Guid.TryParse(run, out var runId))
        return await PostgresNetworkOwnershipChecks.RunAsync(runId, scenario, role, local: topology == "local");

    Console.Error.WriteLine("Usage: pg-k12-ownership <run-uuid> <crash|wedge> <survivor|victim|revive> <network|local>");
    Console.Error.WriteLine("Use the same Release binaries, run UUID and fresh dedicated ENGINE_PREVIEW_SERVER database for all roles.");
    Console.Error.WriteLine("Start survivor first. Launch victim when survivor logs start-victim and revive on that same host when it logs revive.");
    return 2;
}
if (args is ["sqlite-shipped-install"]) return await SqliteShippedInstallChecks.RunAsync();
if (args is ["sqlite-root-terminal-envelope"])
    return await ShippedNativeTerminalEnvelopeChecks.RunAsync(server: false);
if (args is ["server-root-terminal-envelope"])
    return await ShippedNativeTerminalEnvelopeChecks.RunAsync(server: true);
if (args is ["sqlite-root-ingress"]) return await SqliteRootIngressChecks.RunAsync();
if (args is ["root-self-timed-union", var unionProvider and ("server" or "sqlite")])
    return await RootSelfTimedUnionChecks.RunAsync(unionProvider == "server");
if (args is ["tenant-run-rules", var ruleProvider and ("server" or "sqlite")])
    return await TenantRunRuleChecks.RunAsync(ruleProvider == "server");
if (args is ["root-job-writer", var jobWriterProvider and ("server" or "sqlite")])
    return await RootJobWriterChecks.RunAsync(jobWriterProvider == "server");
if (args is ["qualified-job-cascade", var pagedJobs, var pagedChildren, var pagedEnd and ("operator" or "authored"), var pagedCut and ("normal" or "before" or "after" or "missing" or "miskeyed" or "retained" or "expired" or "park-attached" or "park-attached-rollback" or "park-attached-receipt" or "park-attached-result")])
    return await WorkerAssignmentAdmissionChecks.RunAsync(Environment.GetEnvironmentVariable("ENGINE_PREVIEW_SERVER") is not null, cascadeJobs: int.Parse(pagedJobs), cascadeChildren: int.Parse(pagedChildren),
        authoredCascade: pagedEnd == "authored", cascadeCut: pagedCut);
if (args is ["worker-completion-staging", var stagingProvider and ("server" or "sqlite")])
    return await WorkerAssignmentAdmissionChecks.RunAsync(stagingProvider == "server", stagedCompletion: true);
if (args is ["worker-staged-wake"])
    return await WorkerStagedWakeChecks.RunAsync();
if (args is ["worker-queued-wake"])
    return await WorkerStagedWakeChecks.RunQueuedWakeAsync(ScheduleJobChecks.Create);
if (args is ["worker-discovery-boundaries", "server"])
    return await WorkerDiscoveryBoundaries.RunAsync();
if (args is ["worker-discovery-boundaries", "server", "sparse"])
    return await WorkerDiscoveryBoundaries.RunAsync(sparseSweep: true);
if (args is ["worker-receipt-cleanup", var receiptCleanupProvider and ("server" or "sqlite")])
    return await WorkerReceiptCleanupChecks.RunAsync(receiptCleanupProvider == "server");
if (args is ["sqlite-worker-pickup-routes"])
    return await WorkerPickupRouteChecks.RunAsync();
if (args is ["sqlite-worker-pickup-held-reads"])
    return await WorkerPickupRouteChecks.RunHeldReadsAsync();
if (args is ["sqlite-worker-pickup-capacity"])
    return await WorkerPickupRouteChecks.RunCapacityAsync();
if (args is ["sqlite-worker-pickup-synchronous"])
    return await WorkerPickupRouteChecks.RunAsync(synchronous: true);
if (args is ["worker-grant-renewal", var renewProvider and ("server" or "sqlite")])
    return await WorkerAssignmentAdmissionChecks.RunAsync(renewProvider == "server", renewal: true);
if (args is ["worker-assignment-admission", var assignmentProvider and ("server" or "sqlite")])
    return await WorkerAssignmentAdmissionChecks.RunAsync(assignmentProvider == "server");
if (args is ["worker-result-bound-wake", var wakeProvider and ("server" or "sqlite"),
    var wakeMode and ("normal" or "loss-before" or "loss-after" or "kill-queued" or "kill-before" or "kill-after" or
        "dispose-held-turn" or "contended-admission")])
    return await WorkerAssignmentAdmissionChecks.RunAsync(wakeProvider == "server", hostMode: wakeMode);
if (args is ["worker-result-owner-intake", var intakeProvider and ("server" or "sqlite")])
    return await WorkerAssignmentAdmissionChecks.RunAsync(intakeProvider == "server", liveOwner: true);
if (args is ["qualified-parked-worker-result", var qualifiedParkProvider and ("server" or "sqlite"),
    var qualifiedParkCase and ("timely" or "staged" or "stale" or "late" or "expiry" or "rollback" or "lost-ack" or "receipt-expiry" or "renewal" or "broken-result")])
    return await QualifiedParkedWorkerResultChecks.RunAsync(qualifiedParkProvider == "server", qualifiedParkCase);

if (args is ["root-self-timed-park", var parkUnionProvider and ("server" or "sqlite")])
    return await RootSelfTimedParkChecks.RunAsync(parkUnionProvider == "server");
if (args is ["root-failed-delivery-retry", var retryProvider and ("server" or "sqlite")])
    return await RootSelfTimedParkChecks.RunAsync(retryProvider == "server", retryFailed: true);
if (args is ["root-park-retry", var parkRetryProvider and ("server" or "sqlite")])
    return await RootParkRetryChecks.RunAsync(parkRetryProvider == "server");
if (args is ["root-timer-rearm", var rearmProvider and ("server" or "sqlite")])
    return await RootSelfTimedParkChecks.RunAsync(rearmProvider == "server", rearm: true);
if (args is ["sqlite-root-timed-jobs"])
    return await SqliteHostLifetimeChecks.RunTimedJobsAsync();
if (args is ["sqlite-root-held-replies"])
    return await SqliteHostLifetimeChecks.RunHeldRepliesAsync();
if (args is ["root-authored-standalone-events", var optionalBridgeProvider and ("server" or "sqlite"), var optionalRelay and ("enabled" or "disabled")])
    return await AuthoredStandaloneEventOutboxChecks.RunAsync(optionalBridgeProvider == "server", relayEnabled: optionalRelay == "enabled");
if (args is ["sqlite-prepared-starts"])
    return await SqlitePreparedStartChecks.RunAsync();
if (args is ["sqlite-local-job-wakes"])
    return await SqliteLocalJobWakeChecks.RunAsync();
if (args is ["sqlite-held-reply-peer", var sqliteReplyPath])
    return await SqliteHostLifetimeChecks.RunHeldReplyPeerAsync(sqliteReplyPath);
if (args is ["sqlite-root-terminate"])
    return await SqliteHostLifetimeChecks.RunTerminateAsync();
if (args is ["sqlite-root-retirement"])
    return await SqliteHostLifetimeChecks.RunRetirementAsync();
if (args is ["sqlite-root-held-operators"])
    return await SqliteHostLifetimeChecks.RunHeldOperatorsAsync();
if (args is ["sqlite-root-park-opening"])
    return await SqliteHostLifetimeChecks.RunParkOpeningAsync();
if (args is ["sqlite-root-park-arrivals"])
    return await SqliteHostLifetimeChecks.RunParkArrivalsAsync();
if (args is ["sqlite-root-park-recovery"])
    return await SqliteHostLifetimeChecks.RunParkArrivalsAsync(recovery: true);
if (args is ["sqlite-root-park-withheld"])
    return await SqliteHostLifetimeChecks.RunParkArrivalsAsync(recovery: true, authored: true);
if (args is ["sqlite-root-park-inspection"])
    return await SqliteHostLifetimeChecks.RunParkInspectionAsync();
if (args is ["sqlite-root-parked-operators"])
    return await SqliteHostLifetimeChecks.RunParkedOperatorsAsync();
if (args is ["sqlite-root-actor-reads"])
    return await SqliteHostLifetimeChecks.RunActorReadsAsync();
if (args is ["sqlite-paired-labels", var pairsPhase and ("seed" or "resume"), var pairsDirectory])
    return await SqlitePairedLabelChecks.RunAsync(pairsPhase, pairsDirectory);
if (args is ["server-http-owner-loss", var loss and ("before" or "before-late" or "after")])
    return await ServerHttpOwnerLoss.RunAsync(loss);
if (args is ["server-http-owner-process", var pause and ("before" or "after" or "resume"), var ownerRef])
    return await ServerHttpOwnerLoss.RunOwnerAsync(pause, new(ownerRef));
if (args is ["server-http-event-owner-loss"])
    return await ServerHttpOwnerLoss.RunAsync("before", heldEvent: true);
if (args is ["server-http-event-owner-process", var eventPause and ("before" or "resume"), var eventOwnerRef])
    return await ServerHttpOwnerLoss.RunOwnerAsync(eventPause, new(eventOwnerRef), heldEvent: true);
if (args is ["root-prepared-waits", var waitProvider and ("server" or "sqlite")])
    return await PreparedWaitChecks.RunAsync(waitProvider == "server");
if (args is ["root-retained-response", var responseProvider and ("server" or "sqlite")])
    return await RetainedRootResponseChecks.RunAsync(responseProvider == "server");
if (args is [var heldStart and ("server-held-start" or "server-protected-held-start")])
    return await ServerHeldStartChecks.RunAsync(protectedStarts: heldStart == "server-protected-held-start");
if (args is [var childRun and ("shipped-child-workflows" or "protected-child-workflows"),
        var childProvider and ("server" or "sqlite")])
    return childProvider == "server"
        ? await ServerChildWorkflowChecks.RunAsync(protectBirths: childRun == "protected-child-workflows")
        : await SqliteChildWorkflowChecks.RunAsync(protectBirths: childRun == "protected-child-workflows");
if (args is ["server-shipped-format"]) return await ServerShippedFormatChecks.RunAsync();
if (args is ["server-held-callers"]) return await ServerHeldCallerChecks.RunAsync();
if (args is ["server-held-reply-order", var orderCallers, var orderStarts] && int.TryParse(orderCallers, out var callerCount) &&
    int.TryParse(orderStarts, out var startCount))
    return await ServerHeldStartChecks.RunOrderAsync(callerCount, startCount);
if (args is ["server-http-preview", var httpSchedule and ("timely" or "late" or "disconnect" or "slow-body" or "blocked" or "clock-delay")])
    return await ServerHttpPreview.RunAsync(httpSchedule);
if (args is ["server-root-held-direct"])
    return await ServerHeldDirectChecks.RunAsync(afterDeadline: false);
if (args is ["server-root-held-direct", "after-deadline"])
    return await ServerHeldDirectChecks.RunAsync(afterDeadline: true);
if (args is [var flowClusterMode and ("server-cluster-flowchart" or "server-cluster-flowchart-peer"), var flowSize] && int.TryParse(flowSize, out var flowPartitions))
    return await ServerClusterChecks.RunAsync(flowPartitions, flowClusterMode == "server-cluster-flowchart-peer", flowchart: true);
if (args is ["server-host-lifetime"]) return await ServerHostLifetimeChecks.RunAsync();
if (args is ["server-slow-turns"]) return await ServerSlowTurnsChecks.RunAsync();
if (args is ["sqlite-host-lifetime"])
    return await SqliteHostLifetimeChecks.RunAsync();
if (args is ["sqlite-host-lifetime-peer", var sqliteMode and ("refused" or "start" or "kill" or "dispose" or "fault" or "stuck" or "recover"), var sqlitePath])
    return await SqliteHostLifetimeChecks.RunPeerAsync(sqliteMode, sqlitePath);
if (args is ["server-host-watchdog"]) return await ServerHostWatchdogChecks.RunAsync();
if (args is [var clusterMode and ("server-cluster-roots" or "server-cluster-peer" or "server-cluster-crash"), var size] && int.TryParse(size, out var clusterPartitions))
    return await ServerClusterChecks.RunAsync(clusterPartitions, clusterMode == "server-cluster-peer", clusterMode == "server-cluster-crash");
if (args is ["server-discover-roots", var discoveryPhase and ("birth" or "restart"), var discoveryScope] &&
    int.TryParse(discoveryScope, out var selectedPartition))
    return await ServerDiscoveryChecks.RunAsync(selectedPartition, discoveryPhase == "birth");
if (args is ["server-multi-root-secondary", .. var clientArgs]) return await ServerMultiRootClient.SecondaryAsync(clientArgs);
if (args is ["server-multi-root", .. var phaseArgs])
{
    if (phaseArgs is ["birth"]) return await ServerMultiRootChecks.RunAsync([]);
    if (phaseArgs is ["restart", var a, var b]) return await ServerMultiRootChecks.RunAsync([a, b]);
}
if (args is ["server-tenant-start-load", var loadMode and ("limited" or "control"), .. var loadOptions] && loadOptions.Length <= 1)
    return loadOptions is [var count]
        ? await ServerTenantStartLoadChecks.RunAsync(loadMode == "limited", int.Parse(count, System.Globalization.CultureInfo.InvariantCulture))
        : await ServerTenantStartLoadChecks.RunAsync(loadMode == "limited");
if (args is ["shipped-write-budget", var shippedBudgetProvider and ("server" or "sqlite"), .. var shippedBudgetOptions] &&
    shippedBudgetOptions is [] or ["--require-budget"])
    return await ShippedWriteBudget.RunAsync(shippedBudgetProvider == "server",
        requireBudget: shippedBudgetOptions.Length != 0);
if (args is ["shipped-foreach-budget", var forEachProvider and ("server" or "sqlite"), var forEachMode and ("balanced" or "durable"),
    var forEachSize] && int.TryParse(forEachSize, out var forEachCount) && forEachCount is 100 or 1_000)
    return await ShippedWriteBudget.RunAsync(forEachProvider == "server", requireBudget: false,
        forEach: new(forEachMode == "balanced" ? Modes.Balanced : Modes.Durable, forEachCount));
if (args is ["pg-wake-sender"]) return await PostgresWakeSenderChecks.RunAsync();
if (args is [var runtimeCluster and ("server-runtime-cluster" or "server-runtime-cluster-member"), .. var clusterOptions])
{
    var wake = clusterOptions.LastOrDefault() == "wake";
    var sizeArguments = wake ? clusterOptions[..^1] : clusterOptions;
    var partitions = ServerRuntimeCluster.DefaultPartitions;
    if (sizeArguments.Length > 1 || sizeArguments is [var count] && (!int.TryParse(count, out partitions) ||
        partitions is < 4 or > Defaults.ServerPartitions || partitions % 2 != 0))
    {
        Console.Error.WriteLine("Usage: server-runtime-cluster [even partition count from 4 to 1024] [wake]");
        return 2;
    }
    return runtimeCluster == "server-runtime-cluster"
        ? await ServerRuntimeCluster.RunAsync(partitions, wake)
        : await ServerRuntimeCluster.MemberAsync(partitions, wake);
}
if (args is ["server-root-list", .. var listArgs])
{
    if (listArgs is ["birth"]) return await ServerRootListChecks.RunAsync(null);
    if (listArgs is ["restart", var token]) return await ServerRootListChecks.RunAsync(new(token));
}
if (args is ["server-root-inbox"])
    return await ServerRootInboxChecks.RunAsync();
if (args is ["server-held-operator"])
    return await ServerHeldOperatorChecks.RunAsync();
if (args is ["server-root-park", var parkPhase and ("arrivals" or "recovery")])
    return await ServerRootParkOpeningChecks.RunAsync(recovery: parkPhase == "recovery");
if (args is ["server-shipped-history"])
    return await ServerShippedHistoryChecks.RunAsync();
if (args is ["server-root-parked-operators", .. var parkedPart] && parkedPart.Length <= 1)
    return await ServerRootParkedOperatorChecks.RunAsync(parkedPart is [var part] ? part : null);
if (args is ["server-root-state-family"])
    return await ServerRootStateFamilyChecks.RunAsync();
if (args is ["server-root-retention"])
    return await ServerRootRetentionChecks.RunAsync();
if (args is ["server-root-plan-selection"])
    return await ServerRootPlanSelectionChecks.RunAsync();
if (args is ["server-root-then-delete"])
    return await ServerRootThenDeleteChecks.RunAsync();
if (args is ["server-root-retirement"])
    return await ServerRootRetirementChecks.RunAsync();
if (args is ["server-root-terminate", .. var terminateMode] && terminateMode is ([] or ["without-model"]))
    return await ServerRootTerminateChecks.RunAsync(withoutModel: terminateMode is ["without-model"]);
if (args is ["server-root-worker", "atomic-admission"]) return await ServerAtomicAdmissionChecks.RunAsync();
if (args is ["deadlines"]) return await Deadlines.RunAsync();
if (args is ["smoke"]) return await Smoke.RunAsync();
if (args is ["variants", var variantMode]) return await VariantChecks.RunAsync(variantMode);
if (args is ["replay-variants"]) return await ReplayVariantChecks.RunAsync();
if (args is ["join-variants", var joinMode]) return await JoinVariantChecks.RunAsync(joinMode);
if (args is ["join-replay-variants"]) return await JoinReplayVariantChecks.RunAsync();
if (args is [var timerPreview and ("server-delay-preview" or "server-durable-delay-preview" or "server-delay-recall-preview"), .. var timerArgs])
{
    var persistence = timerPreview == "server-durable-delay-preview" ? Modes.Durable : Modes.Balanced;
    var recall = timerPreview == "server-delay-recall-preview";
    if (timerArgs is ["birth"]) return await ServerDelayPreview.RunAsync(persistence, null, recall);
    if (timerArgs is ["restart", var timerRef, var timerEpoch, var timerDue, var timerHandle, var timerCursor] &&
        long.TryParse(timerEpoch, out var oldTimerEpoch) && oldTimerEpoch > 0 && long.TryParse(timerDue, out var savedDue))
        return await ServerDelayPreview.RunAsync(persistence, new(timerRef, oldTimerEpoch, savedDue, timerHandle, timerCursor), recall);
    Console.Error.WriteLine("Use birth or restart <actor> <positive previous epoch> <due> <handle> <cursor>.");
    return 2;
}
if (args is ["server-root-timer"])
    return await ServerRootSelfChecks.RunAsync();
if (args is ["server-root-self-set"])
    return await ServerSelfSetChecks.RunAsync();
if (args is ["park"]) return await ParkChecks.RunAsync(ParkStore.OpenAsync);
if (args is ["expr", var text, .. var vars])
{
    var scope = new Probe(vars.Select(v => v.Split('=')).ToDictionary(p => p[0], p => JsonNode.Parse(p[1])));
    Console.WriteLine(Elsa.Workflows.Engine.Model.Expression.Evaluate(text, scope)?.ToJsonString() ?? "null");
    return 0;
}
if (args is ["create-database", var newDatabase]) { ServerDatabase.Create(newDatabase); return 0; }
if (args is ["drop-database", var oldDatabase]) { ServerDatabase.Drop(oldDatabase); return 0; }
if (args is ["memory", ..]) return await Memory.RunAsync(args.Length > 1 ? int.Parse(args[1]) : 2000);
Console.Error.WriteLine("smoke | variants <mode> | replay-variants | join-variants <mode> | join-replay-variants | " +
    "shipped-write-budget <sqlite|server> [--require-budget] | root-sequenced-journal <sqlite|server> | " +
    "shipped-foreach-budget <sqlite|server> <balanced|durable> <100|1000> | " +
    "playback-writer-parity <sqlite|server> | " +
    "playback-observations <sqlite|server> | long-history-reads <sqlite|server> | terminal-output-encoding <sqlite|server> | " +
    "workbench-http-waits <sqlite|postgres> <executable> | workbench-children <sqlite|postgres> <executable> | " +
    "workbench-recorded-values <sqlite|postgres> <executable> | " +
    "memory [runs] | server-runtime-cluster [partitions] [wake] | pg-wake-sender");
return 2;

/// <summary>The model's own work, in memory: no database, one worker, the in-memory store.</summary>
internal static class Memory
{
    public static async Task<int> RunAsync(int runs)
    {
        var registry = Reference.Registry();
        Console.WriteLine($"| Run | Mode | Allocated per run | Time per run | Commits | State bytes per commit (max) |");
        Console.WriteLine("|---|---|---:|---:|---:|---:|");
        async Task Measure(string name, string mode, Func<Owner, Sizing, int, Task> body)
        {
            var time = 1_000_000L;
            var sizing = new Sizing(new InMemoryFixture(1, () => time).Store);
            var owner = new Owner("n1", 0, sizing, registry, new Network(), () => time);
            await owner.StartAsync();
            for (var i = 0; i < 200; i++) await body(owner, sizing, -i - 1);     // warm up
            sizing.Reset();
            GC.Collect();
            var before = GC.GetAllocatedBytesForCurrentThread();
            var clock = Stopwatch.StartNew();
            for (var i = 0; i < runs; i++) await body(owner, sizing, i);
            clock.Stop();
            var allocated = (GC.GetAllocatedBytesForCurrentThread() - before) / runs;
            var bytes = sizing.Rows == 0 ? "-" : $"{sizing.StateBytes / sizing.Rows} ({sizing.MaxStateBytes})";
            Console.WriteLine($"| {name} | {mode} | {allocated / 1024.0:F1} KiB | {clock.Elapsed.TotalMicroseconds / runs:F0} µs | {(double)sizing.Commits / runs:F1} | {bytes} |");
        }

        Message Start(string workflow, string mode, int i) => new($"{workflow}-{mode}-{i}#start", InstanceRef.In(0, $"{workflow}-{mode}-{i}"), Kinds.Start, Start: NativeModel.Spec(workflow, mode, Wf.Object(("event", "ev"))));
        foreach (var mode in new[] { Modes.Ephemeral, Modes.Balanced, Modes.Durable })
        {
            await Measure("toy model: ten no-ops (the engine alone)", mode, async (o, _, i) =>
            {
                var toy = mode switch { Modes.Ephemeral => Elsa.Actors.Simulation.SequenceInput.Ephemeral, Modes.Durable => Elsa.Actors.Simulation.SequenceInput.Durable, _ => Elsa.Actors.Simulation.SequenceInput.Balanced };
                o.Worker.Post(new Message($"toy-{mode}-{i}", InstanceRef.In(0, $"toy-{mode}-{i}"), Kinds.Start, Start: Elsa.Actors.Simulation.SequenceInput.Spec(10, toy)), fresh: true);
                await o.PumpAsync();
            });
            foreach (var lines in new[] { 10, 40 })
                await Measure($"writeline-sequence, {lines}", mode, async (o, _, i) =>
                {
                    o.Worker.Post(Start($"writeline-sequence-{lines}", mode, i), fresh: true);
                    await o.PumpAsync();
                });
            await Measure("fork-join-resume, start and direct resume", mode, async (o, _, i) =>
            {
                var start = Start("fork-join-resume", mode, i);
                o.Worker.Post(start, fresh: true);
                await o.PumpAsync();
                o.Worker.Post(new Message($"{start.Target}#resume", start.Target, NativeKinds.Resume, Json.Write(new ResumeStimulus("ev"))));
                await o.PumpAsync();
            });
            await Measure("http-reference", mode, async (o, _, _) =>
            {
                var response = await o.Http.SendAsync(new HttpRequest("POST", Reference.HttpPath, Wf.Object(("firstName", "Ada"), ("lastName", "Lovelace"))), o.Worker, mode, () => o.PumpAsync());
                if (response.StatusCode != 200) throw new InvalidOperationException("no answer");
            });
        }
        return 0;
    }
}

internal sealed class Probe(Dictionary<string, JsonNode?> variables) : IScope
{
    public JsonNode? Variable(string name) => variables.GetValueOrDefault(name);
    public JsonNode? Result(string node) => null;
}
