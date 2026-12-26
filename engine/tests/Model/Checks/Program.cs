using System.Diagnostics;
using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.Model.Migration.SqliteFixture;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.Checks;
using Microsoft.EntityFrameworkCore;

// Usage:
//   dotnet ../../engine/tests/Model/Checks/bin/Release/net10.0/Elsa.Workflows.Engine.Model.Checks.dll smoke
//   dotnet ../../engine/tests/Model/Checks/bin/Release/net10.0/Elsa.Workflows.Engine.Model.Checks.dll cost sqlite
//   dotnet ../../engine/tests/Model/Checks/bin/Release/net10.0/Elsa.Workflows.Engine.Model.Checks.dll cost server "<connection string>"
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
    await Elsa.Workbench.Qualification.WorkbenchChecks.RunHttpWaitsAsync(waitsWorkbench, waitsProvider == "server");
    return 0;
}
if (args is ["workbench-children", var childrenProvider and ("sqlite" or "postgres"), var childrenWorkbench])
{
    await Elsa.Workbench.Qualification.WorkbenchChecks.RunChildrenAsync(childrenWorkbench, childrenProvider == "server");
    return 0;
}
if (args is ["workbench-recorded-values", var recordingProvider and ("sqlite" or "postgres"), var recordingWorkbench])
{
    await Elsa.Workbench.Qualification.WorkbenchChecks.RunRecordedValuesAsync(recordingWorkbench, recordingProvider == "server");
    return 0;
}
if (args is ["worker-index-startup", var indexProvider and ("server" or "sqlite")])
    return await WorkerIndexStartupChecks.RunAsync(indexProvider == "server");
if (args is ["migrated-worker-pair", var pairProvider and ("server" or "sqlite"), var pairFence and ("checked" or "in-batch")])
    return await MigratedWorkerPairChecks.RunAsync(pairProvider, pairFence);
if (args is ["migrated-worker-pair-replay", var replayProvider and ("server" or "sqlite"), var replayFence and ("checked" or "in-batch"),
    var pairPath, var pairReference])
    return await MigratedWorkerPairChecks.ReplayAsync(replayProvider, replayFence, pairPath, pairReference);
if (args is ["qualified-inline-root-core"]) return await QualifiedInlineRootCoreChecks.RunAsync();
if (args is ["inline-root-promotion", var inlineProvider and ("server" or "sqlite"), var inlineFence and ("checked" or "in-batch")])
    return await InlineRootPromotionChecks.RunAsync(inlineProvider == "server", inlineFence == "in-batch");
if (args is ["shipped-schedule-owner-mode", var modeProvider and ("server" or "sqlite"), var mode and ("standalone" or "managed")])
    return await ShippedScheduleOwnerModeChecks.RunAsync(modeProvider == "server", mode == "managed");
if (args is ["root-auxiliary-owner", var auxiliaryProvider and ("server" or "sqlite"), var auxiliaryFence and ("checked" or "in-batch")])
    return await RootAuxiliaryOwnerChecks.RunAsync(auxiliaryProvider == "server", auxiliaryFence == "in-batch");
if (args is ["root-managed-schedules", var managedProvider and ("server" or "sqlite"), var managedFence and ("checked" or "in-batch")])
    return await RootScheduleControlChecks.RunAsync(managedProvider == "server", managedFence == "in-batch");
if (args is ["root-schedule-lineage", var lineageProvider and ("server" or "sqlite"), var lineageFence and ("checked" or "in-batch")])
    return await RootScheduleLineageChecks.RunAsync(lineageProvider == "server", lineageFence == "in-batch");
if (args is ["server-live-remote-http"]) return await ServerLiveRemoteHttpChecks.RunAsync();
if (args is ["engine-event-starts", var eventStartProvider and ("server" or "sqlite"), var eventStartFence and ("checked" or "in-batch")])
    return await EngineAuthoredEventChecks.RunStartsAsync(eventStartProvider, eventStartFence == "in-batch");
if (args is ["engine-public-event-replies", var replyEventProvider and ("server" or "sqlite"), var replyEventFence and ("checked" or "in-batch")])
    return await EngineAuthoredEventChecks.RunPublicEventRepliesAsync(replyEventProvider, replyEventFence == "in-batch");
if (args is ["engine-public-event-remote-reply", var remoteEventFence and ("checked" or "in-batch")])
    return await EngineAuthoredEventChecks.RunRemotePublicEventReplyAsync(remoteEventFence == "in-batch");
if (args is ["engine-protected-event-remote-observer"])
    return await EngineAuthoredEventChecks.RunRemotePublicEventReplyAsync(inBatch: true, protectedObserver: true);
if (args is ["engine-public-event-publications", var publicEventProvider and ("server" or "sqlite"), var publicEventFence and ("checked" or "in-batch")])
    return await EngineAuthoredEventChecks.RunPublicEventPublicationsAsync(publicEventProvider, publicEventFence == "in-batch");
if (args is ["engine-public-event-host", var eventHostProvider and ("server" or "sqlite"),
    var eventHostFence and ("checked" or "in-batch")])
    return await EngineAuthoredEventChecks.RunPublicEventHostAsync(eventHostProvider, eventHostFence == "in-batch");
if (args is ["engine-protected-event-observer"])
    return await EngineAuthoredEventChecks.RunPublicEventHostAsync("server", inBatch: true, observeReplies: true);
if (args is ["engine-sb7-broadcast", var sb7Provider and ("server" or "sqlite"), var sb7Fence and ("checked" or "in-batch"),
    var sb7Source and ("outside" or "authored")])
    return await EngineAuthoredEventChecks.RunSb7BroadcastAsync(sb7Provider, sb7Fence == "in-batch", sb7Source == "authored");
if (args is ["engine-paged-event-publication", var pagedEventProvider and ("server" or "sqlite"), var pagedEventFence and ("checked" or "in-batch")])
    return await EngineAuthoredEventChecks.RunPagedEventPublicationAsync(pagedEventProvider, pagedEventFence == "in-batch");
if (args is ["engine-paged-event-owner-replacement", var replacementProvider and ("server" or "sqlite"),
    var replacementFence and ("checked" or "in-batch")])
    return await EngineAuthoredEventChecks.RunPagedEventPublicationAsync(replacementProvider, replacementFence == "in-batch", replaceOwner: true);
if (args is ["engine-paged-event-paused-owner", var pausedProvider and ("server" or "sqlite"),
    var pausedFence and ("checked" or "in-batch"), var pausedPath, var pausedBoundary and ("first-page" or "producer")])
    return await EngineAuthoredEventChecks.RunPausedPagedEventOwnerAsync(pausedProvider, pausedFence == "in-batch", pausedPath,
        afterProducer: pausedBoundary == "producer");
if (args is ["engine-paged-protected-authority-snapshot", var snapshotProvider and ("server" or "sqlite"),
    var snapshotFence and ("checked" or "in-batch")])
    return await EngineAuthoredEventChecks.RunProtectedSnapshotAsync(snapshotProvider, snapshotFence == "in-batch");
if (args is ["engine-paged-event-cleanup", var cleanupProvider and ("server" or "sqlite")])
    return await EngineAuthoredEventChecks.RunPagedEventCleanupAsync(cleanupProvider);
if (args is ["engine-paged-authored-event", var pagedAuthoredProvider and ("server" or "sqlite"), var pagedAuthoredFence and ("checked" or "in-batch")])
    return await EngineAuthoredEventChecks.RunPagedEventPublicationAsync(pagedAuthoredProvider, pagedAuthoredFence == "in-batch", authored: true);
if (args is ["engine-paged-authored-park", var pagedParkProvider and ("server" or "sqlite"), var pagedParkFence and ("checked" or "in-batch")])
    return await EngineAuthoredEventChecks.RunPagedEventPublicationAsync(pagedParkProvider, pagedParkFence == "in-batch", parkPublication: true);
if (args is ["engine-paged-authored-dead-letter", var deadLetterProvider and ("server" or "sqlite"), var deadLetterFence and ("checked" or "in-batch")])
    return await EngineAuthoredEventChecks.RunPagedAuthoredDeadLettersAsync(deadLetterProvider, deadLetterFence == "in-batch");
if (args is ["engine-physical-event-pages", var eventPageProvider and ("server" or "sqlite"), var eventPageFence and ("checked" or "in-batch")])
    return await EngineAuthoredEventChecks.RunPagedEventPublicationAsync(eventPageProvider, eventPageFence == "in-batch", physicalPages: true);
if (args is ["engine-authored-events", var authoredEventProvider and ("server" or "sqlite"), var authoredEventFence and ("checked" or "in-batch")])
    return await EngineAuthoredEventChecks.RunAsync(authoredEventProvider, authoredEventFence == "in-batch");
if (args is ["engine-http-waits"]) return await EngineHttpWaitChecks.RunAsync();
if (args is ["engine-http-waits", var httpWaitProvider and ("server" or "sqlite"), var httpWaitFence and ("checked" or "in-batch")])
    return await EngineHttpWaitChecks.RunAsync(httpWaitProvider, httpWaitFence == "in-batch");
if (args is ["pg-root-poll-plan"]) return await PostgresRootPollPlanChecks.RunAsync();
if (args is ["root-due-backlog", var backlogProvider and ("server" or "sqlite"), var backlogFence and ("checked" or "in-batch")])
    return await RootDueBacklogChecks.RunAsync(backlogProvider == "server", backlogFence == "in-batch");
if (args is ["root-admission-pressure", var pressureProvider and ("server" or "sqlite"), var pressureFence and ("checked" or "in-batch")])
    return await RootAdmissionPressureChecks.RunAsync(pressureProvider == "server", pressureFence == "in-batch");
if (args is ["server-start-brake"]) return await ServerStartBrakeChecks.RunAsync();
if (args is ["sqlite-start-brake"]) return await SqliteStartBrakeChecks.RunAsync();
if (args is ["shipped-delay-recovery", var delayProvider and ("server" or "sqlite"), var delayFence and ("checked" or "in-batch")])
    return await ShippedDelayRecoveryChecks.RunAsync(delayProvider == "server", delayFence == "in-batch");
if (args is ["root-sequenced-journal", var journalProvider and ("server" or "sqlite"), var journalFence and ("checked" or "in-batch")])
    return await ShippedDelayRecoveryChecks.RunAsync(journalProvider == "server", journalFence == "in-batch", sequencedJournal: true);
if (args is ["server-root-operators", "admit"])
    return await ServerRootOperatorChecks.RunAsync(null);
if (args is ["server-root-operators", var defaultOperatorPhase and ("read" or "resume"), var operatorA, var operatorB, var operatorC])
    return await ServerRootOperatorChecks.RunAsync([operatorA, operatorB, operatorC], resume: defaultOperatorPhase == "resume");
if (args is ["server-root-operators", var operatorFence and ("in-batch" or "checked"), .. var operatorArgs])
{
    if (operatorArgs is ["admit"]) return await ServerRootOperatorChecks.RunAsync(null, operatorFence == "in-batch");
    if (operatorArgs is [var operatorPhase and ("read" or "resume"), var a, var b, var c])
        return await ServerRootOperatorChecks.RunAsync([a, b, c], operatorFence == "in-batch", operatorPhase == "resume");
}
if (args is ["sqlite-plan-projection", ..]) return await SqlitePlanFixtureCommand.RunAsync(args);
if (args is ["engine-public-event-failed-delivery", var eventRetryProvider and ("server" or "sqlite"), var eventRecovery and ("resume" or "retry")])
    return await EngineAuthoredEventChecks.RunFailedPublicEventRecoveryAsync(eventRetryProvider, eventRecovery == "retry");
if (args is ["engine-public-event-recover", var recoverEventProvider and ("server" or "sqlite"), var recoverEventFence and ("checked" or "in-batch")])
    return await EngineAuthoredEventChecks.RunPublicEventRecoverAsync(recoverEventProvider, recoverEventFence == "in-batch");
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
if (args is ["sqlite-root-terminal-envelope", var sqliteTerminalFence and ("checked" or "in-batch")])
    return await ShippedNativeTerminalEnvelopeChecks.RunAsync(server: false, inBatch: sqliteTerminalFence == "in-batch");
if (args is ["server-root-terminal-envelope", var terminalFence and ("checked" or "in-batch")])
    return await ShippedNativeTerminalEnvelopeChecks.RunAsync(server: true, inBatch: terminalFence == "in-batch");
if (args is ["sqlite-root-ingress"]) return await SqliteRootIngressChecks.RunAsync();
if (args is ["root-self-timed-union", var unionProvider and ("server" or "sqlite"), var unionFence and ("checked" or "in-batch")])
    return await RootSelfTimedUnionChecks.RunAsync(unionProvider == "server", unionFence == "in-batch");
if (args is ["tenant-run-rules", var ruleProvider and ("server" or "sqlite"), var ruleFence and ("checked" or "in-batch")])
    return await TenantRunRuleChecks.RunAsync(ruleProvider == "server", ruleFence == "in-batch");
if (args is ["root-job-writer", var jobWriterProvider and ("server" or "sqlite"), var jobWriterFence and ("checked" or "in-batch")])
    return await RootJobWriterChecks.RunAsync(jobWriterProvider == "server", jobWriterFence == "in-batch");
if (args is ["qualified-job-cascade", var pagedJobs, var pagedChildren, var pagedEnd and ("operator" or "authored"), var pagedCut and ("normal" or "before" or "after" or "missing" or "miskeyed" or "retained" or "expired" or "park-attached" or "park-attached-rollback" or "park-attached-receipt" or "park-attached-result"), var pagedFence and ("checked" or "in-batch")])
    return await WorkerAssignmentAdmissionChecks.RunAsync(Environment.GetEnvironmentVariable("ENGINE_PREVIEW_SERVER") is not null,
        pagedFence == "in-batch", cascadeJobs: int.Parse(pagedJobs), cascadeChildren: int.Parse(pagedChildren),
        authoredCascade: pagedEnd == "authored", cascadeCut: pagedCut);
if (args is ["worker-completion-staging", var stagingProvider and ("server" or "sqlite"), var stagingFence and ("checked" or "in-batch")])
    return await WorkerAssignmentAdmissionChecks.RunAsync(stagingProvider == "server", stagingFence == "in-batch", stagedCompletion: true);
if (args is ["worker-staged-wake"])
    return await WorkerStagedWakeChecks.RunAsync();
if (args is ["worker-queued-wake"])
    return await WorkerStagedWakeChecks.RunQueuedWakeAsync();
if (args is ["worker-discovery-boundaries", "server", var boundaryFence and ("checked" or "in-batch")])
    return await WorkerDiscoveryBoundaries.RunAsync(boundaryFence == "in-batch");
if (args is ["worker-discovery-boundaries", "server", var sparseFence and ("checked" or "in-batch"), "sparse"])
    return await WorkerDiscoveryBoundaries.RunAsync(sparseFence == "in-batch", sparseSweep: true);
if (args is ["worker-receipt-cleanup", var receiptCleanupProvider and ("server" or "sqlite"), var receiptCleanupFence and ("checked" or "in-batch")])
    return await WorkerReceiptCleanupChecks.RunAsync(receiptCleanupProvider == "server", receiptCleanupFence == "in-batch");
if (args is ["sqlite-worker-pickup-routes", var pickupFence and ("checked" or "in-batch")])
    return await WorkerPickupRouteChecks.RunAsync(pickupFence == "in-batch");
if (args is ["sqlite-worker-pickup-held-reads", var readFence and ("checked" or "in-batch")])
    return await WorkerPickupRouteChecks.RunHeldReadsAsync(readFence == "in-batch");
if (args is ["sqlite-worker-pickup-capacity", var capacityFence and ("checked" or "in-batch")])
    return await WorkerPickupRouteChecks.RunCapacityAsync(capacityFence == "in-batch");
if (args is ["sqlite-worker-pickup-synchronous", var synchronousFence and ("checked" or "in-batch")])
    return await WorkerPickupRouteChecks.RunAsync(synchronousFence == "in-batch", synchronous: true);
if (args is ["worker-grant-renewal", var renewProvider and ("server" or "sqlite"), var renewFence and ("checked" or "in-batch")])
    return await WorkerAssignmentAdmissionChecks.RunAsync(renewProvider == "server", renewFence == "in-batch", renewal: true);
if (args is ["worker-assignment-admission", var assignmentProvider and ("server" or "sqlite"), var assignmentFence and ("checked" or "in-batch")])
    return await WorkerAssignmentAdmissionChecks.RunAsync(assignmentProvider == "server", assignmentFence == "in-batch");
if (args is ["worker-result-bound-wake", var wakeProvider and ("server" or "sqlite"), var wakeFence and ("checked" or "in-batch"),
    var wakeMode and ("normal" or "loss-before" or "loss-after" or "kill-queued" or "kill-before" or "kill-after" or
        "dispose-held-turn" or "contended-admission")])
    return await WorkerAssignmentAdmissionChecks.RunAsync(wakeProvider == "server", wakeFence == "in-batch", hostMode: wakeMode);
if (args is ["worker-result-owner-intake", var intakeProvider and ("server" or "sqlite"), var intakeFence and ("checked" or "in-batch")])
    return await WorkerAssignmentAdmissionChecks.RunAsync(intakeProvider == "server", intakeFence == "in-batch", liveOwner: true);
if (args is ["qualified-parked-worker-result", var qualifiedParkProvider and ("server" or "sqlite"),
    var qualifiedParkFence and ("checked" or "in-batch"),
    var qualifiedParkCase and ("timely" or "staged" or "stale" or "late" or "expiry" or "rollback" or "lost-ack" or "receipt-expiry" or "renewal" or "broken-result")])
    return await QualifiedParkedWorkerResultChecks.RunAsync(qualifiedParkProvider == "server", qualifiedParkFence == "in-batch", qualifiedParkCase);

if (args is ["root-self-timed-park", var parkUnionProvider and ("server" or "sqlite"), var parkUnionFence and ("checked" or "in-batch")])
    return await RootSelfTimedParkChecks.RunAsync(parkUnionProvider == "server", parkUnionFence == "in-batch");
if (args is ["root-failed-delivery-retry", var retryProvider and ("server" or "sqlite"), var retryFence and ("checked" or "in-batch")])
    return await RootSelfTimedParkChecks.RunAsync(retryProvider == "server", retryFence == "in-batch", retryFailed: true);
if (args is ["root-timer-rearm", var rearmProvider and ("server" or "sqlite"), var rearmFence and ("checked" or "in-batch")])
    return await RootSelfTimedParkChecks.RunAsync(rearmProvider == "server", rearmFence == "in-batch", rearm: true);
if (args is ["sqlite-root-timed-jobs", var sqliteJobFence and ("checked" or "in-batch")])
    return await SqliteHostLifetimeChecks.RunTimedJobsAsync(sqliteJobFence == "in-batch");
if (args is ["sqlite-root-held-replies", var sqliteReplyFence and ("checked" or "in-batch")])
    return await SqliteHostLifetimeChecks.RunHeldRepliesAsync(sqliteReplyFence == "in-batch");
if (args is ["root-authored-standalone-events", var optionalBridgeProvider and ("server" or "sqlite"),
        var optionalBridgeFence and ("checked" or "in-batch"), var optionalRelay and ("enabled" or "disabled")])
    return await AuthoredStandaloneEventOutboxChecks.RunAsync(optionalBridgeProvider == "server",
        optionalBridgeFence == "in-batch", relayEnabled: optionalRelay == "enabled");
if (args is ["sqlite-prepared-starts", var preparedFence and ("checked" or "in-batch")])
    return await SqlitePreparedStartChecks.RunAsync(preparedFence == "in-batch");
if (args is ["sqlite-local-job-wakes", var localJobWakeFence and ("checked" or "in-batch")])
    return await SqliteLocalJobWakeChecks.RunAsync(localJobWakeFence == "in-batch");
if (args is ["sqlite-held-reply-peer", var sqliteReplyPath, var sqlitePeerFence and ("checked" or "in-batch")])
    return await SqliteHostLifetimeChecks.RunHeldReplyPeerAsync(sqliteReplyPath, sqlitePeerFence == "in-batch");
if (args is ["sqlite-root-terminate", var sqliteTerminateFence and ("checked" or "in-batch")])
    return await SqliteHostLifetimeChecks.RunTerminateAsync(sqliteTerminateFence == "in-batch");
if (args is ["sqlite-root-retirement", var sqliteRetireFence and ("checked" or "in-batch")])
    return await SqliteHostLifetimeChecks.RunRetirementAsync(sqliteRetireFence == "in-batch");
if (args is ["sqlite-root-held-operators", var sqliteOperatorFence and ("checked" or "in-batch")])
    return await SqliteHostLifetimeChecks.RunHeldOperatorsAsync(sqliteOperatorFence == "in-batch");
if (args is ["sqlite-root-park-opening", var sqliteParkFence and ("checked" or "in-batch")])
    return await SqliteHostLifetimeChecks.RunParkOpeningAsync(sqliteParkFence == "in-batch");
if (args is ["sqlite-root-park-arrivals", var sqliteParkArrivalFence and ("checked" or "in-batch")])
    return await SqliteHostLifetimeChecks.RunParkArrivalsAsync(sqliteParkArrivalFence == "in-batch");
if (args is ["sqlite-root-park-recovery", var sqliteParkRecoverFence and ("checked" or "in-batch")])
    return await SqliteHostLifetimeChecks.RunParkArrivalsAsync(sqliteParkRecoverFence == "in-batch", recovery: true);
if (args is ["sqlite-root-park-withheld", var sqliteWithheldFence and ("checked" or "in-batch")])
    return await SqliteHostLifetimeChecks.RunParkArrivalsAsync(sqliteWithheldFence == "in-batch", recovery: true, authored: true);
if (args is ["sqlite-root-park-inspection", var sqliteInspectFence and ("checked" or "in-batch")])
    return await SqliteHostLifetimeChecks.RunParkInspectionAsync(sqliteInspectFence == "in-batch");
if (args is ["sqlite-root-parked-operators", var sqliteParkedOperatorFence and ("checked" or "in-batch")])
    return await SqliteHostLifetimeChecks.RunParkedOperatorsAsync(sqliteParkedOperatorFence == "in-batch");
if (args is ["sqlite-root-actor-reads", var sqliteReadsFence and ("checked" or "in-batch")])
    return await SqliteHostLifetimeChecks.RunActorReadsAsync(sqliteReadsFence == "in-batch");
if (args is ["sqlite-paired-labels", var pairsPhase and ("seed" or "resume"), var pairsDirectory])
    return await SqlitePairedLabelChecks.RunAsync(pairsPhase, pairsDirectory);
if (args is ["server-http-owner-loss", var ownerFence and ("checked" or "in-batch"), var loss and ("before" or "before-late" or "after")])
    return await ServerHttpOwnerLoss.RunAsync(ownerFence, loss);
if (args is ["server-http-owner-process", var workerFence and ("checked" or "in-batch"), var pause and ("before" or "after" or "resume"), var ownerRef])
    return await ServerHttpOwnerLoss.RunOwnerAsync(workerFence, pause, new(ownerRef));
if (args is ["server-http-event-owner-loss", var eventOwnerFence and ("checked" or "in-batch")])
    return await ServerHttpOwnerLoss.RunAsync(eventOwnerFence, "before", heldEvent: true);
if (args is ["server-http-event-owner-process", var eventWorkerFence and ("checked" or "in-batch"), var eventPause and ("before" or "resume"), var eventOwnerRef])
    return await ServerHttpOwnerLoss.RunOwnerAsync(eventWorkerFence, eventPause, new(eventOwnerRef), heldEvent: true);
if (args is ["root-prepared-waits", var waitProvider and ("server" or "sqlite"), var waitFence and ("checked" or "in-batch")])
    return await PreparedWaitChecks.RunAsync(waitProvider == "server", waitFence == "in-batch");
if (args is ["root-retained-response", var responseProvider and ("server" or "sqlite"), var responseFence and ("checked" or "in-batch")])
    return await RetainedRootResponseChecks.RunAsync(responseProvider == "server", responseFence == "in-batch");
if (args is [var heldStart and ("server-held-start" or "server-protected-held-start")])
    return await ServerHeldStartChecks.RunAsync(protectedStarts: heldStart == "server-protected-held-start");
if (args is [var childRun and ("shipped-child-workflows" or "protected-child-workflows"),
        var childProvider and ("server" or "sqlite"), var childFence and ("checked" or "in-batch" or "default")])
    return childProvider == "server"
        ? await ServerChildWorkflowChecks.RunAsync(childFence == "default" ? null : childFence == "in-batch",
            protectBirths: childRun == "protected-child-workflows")
        : await SqliteChildWorkflowChecks.RunAsync(childFence != "checked",
            protectBirths: childRun == "protected-child-workflows");
if (args is ["server-shipped-format"]) return await ServerShippedFormatChecks.RunAsync();
if (args is ["server-shipped-format", var shippedFence and ("checked" or "in-batch")])
    return await ServerShippedFormatChecks.RunAsync(shippedFence == "in-batch");
if (args is ["server-held-callers"]) return await ServerHeldCallerChecks.RunAsync();
if (args is ["server-held-reply-order", var orderCallers, var orderStarts] && int.TryParse(orderCallers, out var callerCount) &&
    int.TryParse(orderStarts, out var startCount))
    return await ServerHeldStartChecks.RunOrderAsync(callerCount, startCount);
if (args is ["server-http-preview", var httpFence and ("checked" or "in-batch"), var httpSchedule and ("timely" or "late" or "disconnect" or "slow-body" or "blocked" or "clock-delay")])
    return await ServerHttpPreview.RunAsync(httpFence == "in-batch", httpSchedule);
if (args is ["server-root-held-direct", var replyFence and ("checked" or "in-batch")])
    return await ServerHeldDirectChecks.RunAsync(replyFence == "in-batch", afterDeadline: false);
if (args is ["server-root-held-direct", var delayedReplyFence and ("checked" or "in-batch"), "after-deadline"])
    return await ServerHeldDirectChecks.RunAsync(delayedReplyFence == "in-batch", afterDeadline: true);
if (args is [var flowClusterMode and ("server-cluster-flowchart" or "server-cluster-flowchart-peer"), var flowSize] && int.TryParse(flowSize, out var flowPartitions))
    return await ServerClusterChecks.RunAsync(flowPartitions, flowClusterMode == "server-cluster-flowchart-peer", flowchart: true);
if (args is ["server-host-lifetime"]) return await ServerHostLifetimeChecks.RunAsync();
if (args is ["sqlite-host-lifetime", var sqliteFence and ("checked" or "in-batch")])
    return await SqliteHostLifetimeChecks.RunAsync(sqliteFence == "in-batch");
if (args is ["sqlite-host-lifetime-peer", var sqliteMode and ("refused" or "start" or "kill" or "dispose" or "fault" or "stuck" or "recover"), var sqlitePath,
    var peerFence and ("checked" or "in-batch")])
    return await SqliteHostLifetimeChecks.RunPeerAsync(sqliteMode, sqlitePath, peerFence == "in-batch");
if (args is ["server-host-watchdog"]) return await ServerHostWatchdogChecks.RunAsync();
if (args is [var clusterMode and ("server-cluster-roots" or "server-cluster-peer" or "server-cluster-crash"), var size] && int.TryParse(size, out var clusterPartitions))
    return await ServerClusterChecks.RunAsync(clusterPartitions, clusterMode == "server-cluster-peer", clusterMode == "server-cluster-crash");
if (args is ["server-discover-roots", var discoveryPhase and ("birth" or "restart"), var discoveryScope, .. var modes] &&
    int.TryParse(discoveryScope, out var selectedPartition))
{
    if (modes is []) return await ServerDiscoveryChecks.RunAsync(selectedPartition, discoveryPhase == "birth");
    if (modes is [var discoveryFence and ("in-batch" or "checked")])
        return await ServerDiscoveryChecks.RunAsync(selectedPartition, discoveryPhase == "birth", discoveryFence == "in-batch");
}
if (args is ["server-multi-root-secondary", .. var clientArgs]) return await ServerMultiRootClient.SecondaryAsync(clientArgs);
if (args is ["server-multi-root", var fence and ("in-batch" or "checked"), .. var phaseArgs])
{
    if (phaseArgs is ["birth"]) return await ServerMultiRootChecks.RunAsync([], fence == "in-batch");
    if (phaseArgs is ["restart", var a, var b]) return await ServerMultiRootChecks.RunAsync([a, b], fence == "in-batch");
}
if (args is ["server-tenant-start-load", var loadMode and ("limited" or "control"), .. var loadOptions] && loadOptions.Length <= 1)
    return loadOptions is [var count]
        ? await ServerTenantStartLoadChecks.RunAsync(loadMode == "limited", int.Parse(count, System.Globalization.CultureInfo.InvariantCulture))
        : await ServerTenantStartLoadChecks.RunAsync(loadMode == "limited");
if (args is ["shipped-write-budget", var shippedBudgetProvider and ("server" or "sqlite"),
    var shippedBudgetFence and ("checked" or "in-batch"), .. var shippedBudgetOptions] &&
    shippedBudgetOptions is [] or ["--require-budget"])
    return await ShippedWriteBudget.RunAsync(shippedBudgetProvider == "server", shippedBudgetFence == "in-batch",
        requireBudget: shippedBudgetOptions.Length != 0);
if (args is ["shipped-foreach-budget", var forEachProvider and ("server" or "sqlite"), var forEachMode and ("balanced" or "durable"),
    var forEachSize] && int.TryParse(forEachSize, out var forEachCount) && forEachCount is 100 or 1_000)
    return await ShippedWriteBudget.RunAsync(forEachProvider == "server", inBatch: true, requireBudget: false,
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
if (args is ["server-root-list", var listFence and ("checked" or "in-batch"), .. var listArgs])
{
    if (listArgs is ["birth"]) return await ServerRootListChecks.RunAsync(listFence == "in-batch", null);
    if (listArgs is ["restart", var token]) return await ServerRootListChecks.RunAsync(listFence == "in-batch", new(token));
}
if (args is ["server-root-inbox", var inboxFence and ("in-batch" or "checked")])
    return await ServerRootInboxChecks.RunAsync(inboxFence == "in-batch");
if (args is ["server-held-operator", var heldOperatorFence and ("in-batch" or "checked")])
    return await ServerHeldOperatorChecks.RunAsync(heldOperatorFence == "in-batch");
if (args is ["server-root-park", var parkFence and ("checked" or "in-batch"), var parkPhase and ("arrivals" or "recovery")])
    return await ServerRootParkOpeningChecks.RunAsync(parkFence == "in-batch", recovery: parkPhase == "recovery");
if (args is ["server-shipped-history", var shippedHistoryFence and ("checked" or "in-batch")])
    return await ServerShippedHistoryChecks.RunAsync(shippedHistoryFence == "in-batch");
if (args is ["server-root-parked-operators", var parkedFence and ("checked" or "in-batch"), .. var parkedPart] && parkedPart.Length <= 1)
    return await ServerRootParkedOperatorChecks.RunAsync(parkedFence == "in-batch", parkedPart is [var part] ? part : null);
if (args is ["server-root-state-family", var familyFence and ("checked" or "in-batch")])
    return await ServerRootStateFamilyChecks.RunAsync(familyFence == "in-batch");
if (args is ["server-root-retention", var policyFence and ("in-batch" or "checked")])
    return await ServerRootRetentionChecks.RunAsync(policyFence == "in-batch");
if (args is ["server-root-plan-selection", var planFence and ("in-batch" or "checked")])
    return await ServerRootPlanSelectionChecks.RunAsync(planFence == "in-batch");
if (args is ["server-root-then-delete", var thenFence and ("in-batch" or "checked")])
    return await ServerRootThenDeleteChecks.RunAsync(thenFence == "in-batch");
if (args is ["server-root-retirement", var retirementFence and ("in-batch" or "checked")])
    return await ServerRootRetirementChecks.RunAsync(retirementFence == "in-batch");
if (args is ["server-root-terminate", var terminateFence and ("in-batch" or "checked"), .. var terminateMode] && terminateMode is ([] or ["without-model"]))
    return await ServerRootTerminateChecks.RunAsync(terminateFence == "in-batch", withoutModel: terminateMode is ["without-model"]);
if (args is ["server-root-worker", "atomic-admission"]) return await ServerAtomicAdmissionChecks.RunAsync();
if (args is ["deadlines"]) return await Deadlines.RunAsync();
if (args is ["smoke"]) return await Smoke.RunAsync();
if (args is ["variants", var variantMode]) return await VariantChecks.RunAsync(variantMode);
if (args is ["replay-variants"]) return await ReplayVariantChecks.RunAsync();
if (args is ["join-variants", var joinMode]) return await JoinVariantChecks.RunAsync(joinMode);
if (args is ["join-replay-variants"]) return await JoinReplayVariantChecks.RunAsync();
if (args is [var timerPreview and ("server-delay-preview" or "server-durable-delay-preview" or "server-delay-recall-preview"), var timerFence and ("checked" or "in-batch"), .. var timerArgs])
{
    var persistence = timerPreview == "server-durable-delay-preview" ? Modes.Durable : Modes.Balanced;
    var recall = timerPreview == "server-delay-recall-preview";
    if (timerArgs is ["birth"]) return await ServerDelayPreview.RunAsync(timerFence == "in-batch", persistence, null, recall);
    if (timerArgs is ["restart", var timerRef, var timerEpoch, var timerDue, var timerHandle, var timerCursor] &&
        long.TryParse(timerEpoch, out var oldTimerEpoch) && oldTimerEpoch > 0 && long.TryParse(timerDue, out var savedDue))
        return await ServerDelayPreview.RunAsync(timerFence == "in-batch", persistence, new(timerRef, oldTimerEpoch, savedDue, timerHandle, timerCursor), recall);
    Console.Error.WriteLine("Use birth or restart <actor> <positive previous epoch> <due> <handle> <cursor>.");
    return 2;
}
if (args is ["server-root-timer", var selfFence and ("checked" or "in-batch")])
    return await ServerRootSelfChecks.RunAsync(selfFence == "in-batch");
if (args is ["server-root-self-set", var setFence and ("checked" or "in-batch")])
    return await ServerSelfSetChecks.RunAsync(setFence == "in-batch");
if (args is ["park"]) return await ParkChecks.RunAsync();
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
    "shipped-write-budget <sqlite|server> <checked|in-batch> [--require-budget] | root-sequenced-journal <sqlite|server> <checked|in-batch> | " +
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
            var sizing = new Sizing(new InMemoryStore(1, () => time));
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
                var toy = mode switch { Modes.Ephemeral => Elsa.Workflows.Engine.Simulation.Sequence.Ephemeral, Modes.Durable => Elsa.Workflows.Engine.Simulation.Sequence.Durable, _ => Elsa.Workflows.Engine.Simulation.Sequence.Balanced };
                o.Worker.Post(new Message($"toy-{mode}-{i}", InstanceRef.In(0, $"toy-{mode}-{i}"), Kinds.Start, Start: Elsa.Workflows.Engine.Simulation.Sequence.Spec(10, toy)), fresh: true);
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
