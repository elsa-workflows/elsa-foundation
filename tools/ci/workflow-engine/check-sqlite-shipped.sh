#!/usr/bin/env bash
set -euo pipefail
runner=${1:?Pass the path to Elsa.Workflows.Engine.Model.Checks.dll}

dotnet "$runner" sqlite-shipped-install
dotnet "$runner" sqlite-root-ingress
dotnet "$runner" worker-index-startup sqlite
dotnet "$runner" shipped-child-workflows sqlite
# A restarted owner settles a protected parent from its child's store-written completion notice (#6350).
dotnet "$runner" inline-root-promotion sqlite
dotnet "$runner" root-failed-delivery-retry sqlite
dotnet "$runner" root-park-retry sqlite
dotnet "$runner" root-managed-schedules sqlite
dotnet "$runner" root-auxiliary-owner sqlite
dotnet "$runner" playback-observations sqlite
dotnet "$runner" long-history-reads sqlite
dotnet "$runner" playback-writer-parity sqlite
dotnet "$runner" terminal-output-encoding sqlite
dotnet "$runner" engine-public-event-failed-delivery sqlite retry
dotnet "$runner" engine-public-event-failed-delivery sqlite resume
dotnet "$runner" shipped-delay-recovery sqlite
dotnet "$runner" engine-http-waits sqlite
dotnet "$runner" sqlite-host-lifetime
dotnet "$runner" sqlite-local-job-wakes
dotnet "$runner" tenant-run-rules sqlite
dotnet "$runner" root-job-writer sqlite
dotnet "$runner" migrated-worker-pair sqlite
for check in sqlite-root-timed-jobs sqlite-root-held-replies sqlite-root-terminate sqlite-root-retirement \
    sqlite-root-held-operators sqlite-root-park-opening sqlite-root-park-arrivals sqlite-root-park-inspection sqlite-root-parked-operators \
    sqlite-root-park-recovery sqlite-root-park-withheld sqlite-root-actor-reads; do
  dotnet "$runner" "$check"
done

dotnet "$runner" worker-staged-wake
dotnet "$runner" worker-queued-wake

# These checks create separate opt-in stores and do not open the shipped-format fixtures above.
for check in worker-assignment-admission worker-result-owner-intake worker-grant-renewal worker-completion-staging worker-receipt-cleanup; do
  dotnet "$runner" "$check" sqlite
done
dotnet "$runner" sqlite-worker-pickup-routes
dotnet "$runner" sqlite-worker-pickup-held-reads
dotnet "$runner" sqlite-worker-pickup-capacity
dotnet "$runner" sqlite-worker-pickup-synchronous
for scenario in normal kill-queued kill-before kill-after dispose-held-turn contended-admission; do
  dotnet "$runner" worker-result-bound-wake sqlite "$scenario"
done
for scenario in timely staged renewal broken-result; do
  dotnet "$runner" qualified-parked-worker-result sqlite "$scenario"
done
env -u ENGINE_PREVIEW_SERVER dotnet "$runner" qualified-job-cascade 1000 1 authored normal
env -u ENGINE_PREVIEW_SERVER dotnet "$runner" qualified-job-cascade 1001 1 operator retained
env -u ENGINE_PREVIEW_SERVER dotnet "$runner" qualified-job-cascade 1001 1 operator park-attached
env -u ENGINE_PREVIEW_SERVER dotnet "$runner" qualified-job-cascade 1001 1 operator park-attached-result
