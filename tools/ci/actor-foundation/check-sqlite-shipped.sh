#!/usr/bin/env bash
set -euo pipefail
runner=${1:?Pass the path to Kernel.Native.Run.dll}

dotnet "$runner" sqlite-shipped-install
dotnet "$runner" sqlite-root-ingress
dotnet "$runner" worker-index-startup sqlite
dotnet "$runner" shipped-child-workflows sqlite in-batch
# A restarted owner settles a protected parent from its child's store-written completion notice (#6350).
dotnet "$runner" inline-root-promotion sqlite in-batch
dotnet "$runner" root-failed-delivery-retry sqlite in-batch
dotnet "$runner" playback-observations sqlite
dotnet "$runner" playback-writer-parity sqlite
dotnet "$runner" terminal-output-encoding sqlite
dotnet "$runner" kernel-public-event-failed-delivery sqlite retry
dotnet "$runner" kernel-public-event-failed-delivery sqlite resume
for fence in checked in-batch; do
  dotnet "$runner" shipped-delay-recovery sqlite "$fence"
  dotnet "$runner" kernel-http-waits sqlite "$fence"
  dotnet "$runner" sqlite-host-lifetime "$fence" shipped
  dotnet "$runner" sqlite-local-job-wakes "$fence"
  dotnet "$runner" tenant-run-rules sqlite "$fence"
  # Also refuses a changed deadline, a reused job generation and a job counter that goes back.
  dotnet "$runner" root-timed-job-overlap sqlite "$fence" overlap
  dotnet "$runner" migrated-worker-pair sqlite "$fence"
  # A store keeps the worker tenant, or the absence of one, of its first owner.
  for role in direct assigned; do
    dotnet "$runner" worker-owner-mode sqlite "$fence" "$role"
  done
  for check in sqlite-root-timed-jobs sqlite-root-held-replies sqlite-root-terminate sqlite-root-retirement \
      sqlite-root-held-operators sqlite-root-park-opening sqlite-root-park-arrivals sqlite-root-park-inspection sqlite-root-parked-operators \
      sqlite-root-park-recovery sqlite-root-park-cohort sqlite-root-actor-reads sqlite-root-workflow-history; do
    dotnet "$runner" "$check" "$fence"
  done
done

dotnet "$runner" worker-staged-wake
dotnet "$runner" worker-queued-wake

# These checks create separate opt-in stores and do not open the shipped-format fixtures above.
for check in worker-assignment-admission worker-result-owner-intake worker-grant-renewal worker-completion-staging worker-receipt-cleanup; do
  for fence in checked in-batch; do
    dotnet "$runner" "$check" sqlite "$fence"
  done
done
for fence in checked in-batch; do
  dotnet "$runner" sqlite-worker-pickup-routes "$fence"
  dotnet "$runner" sqlite-worker-pickup-held-reads "$fence"
  dotnet "$runner" sqlite-worker-pickup-route-refill "$fence"
  dotnet "$runner" sqlite-worker-pickup-capacity "$fence"
  dotnet "$runner" sqlite-worker-pickup-synchronous "$fence"
  for scenario in normal kill-queued kill-before kill-after dispose-held-turn contended-admission; do
    dotnet "$runner" worker-result-bound-wake sqlite "$fence" "$scenario"
  done
  for scenario in timely staged renewal-refusal; do
    dotnet "$runner" qualified-parked-worker-result sqlite "$fence" "$scenario"
  done
  env -u KERNEL_PREVIEW_POSTGRES dotnet "$runner" qualified-job-cascade 1000 1 authored normal "$fence"
  env -u KERNEL_PREVIEW_POSTGRES dotnet "$runner" qualified-job-cascade 1001 1 operator retained "$fence"
  env -u KERNEL_PREVIEW_POSTGRES dotnet "$runner" qualified-job-cascade 1001 1 operator park-attached "$fence"
done
