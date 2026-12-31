using Elsa.Cluster.Core.Exceptions;
using Elsa.Cluster.Core.Models;
using Elsa.Cluster.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Elsa.Cluster.EntityFrameworkCore;

/// <summary>
/// Drives the host's member through the host's own lifecycle: it joins as the host
/// is prepared, becomes active once the host has started, heartbeats on a fixed interval, drains as the host begins to stop,
/// and leaves once it has stopped. Registered after the module's migrator, so the table exists before the join.
/// </summary>
/// <remarks>
/// <para>
/// The join waits while another incarnation of the host id is still live, one heartbeat interval between attempts, each
/// refusal logged as a warning naming the incarnation it waits on. If that incarnation renews in the meantime, it is a
/// live duplicate: the join throws and stops the host rather than retrying forever.
/// </para>
/// <para>
/// The heartbeat never backs off. A failed one is followed by the next one a heartbeat interval later, so a store outage
/// can never stretch the interval past the expiry period the way a widening backoff would. The member keeps
/// heartbeating while it drains, so it stays counted until it has really stopped.
/// </para>
/// <para>
/// A member that finds itself displaced stops the host. Another process now holds its host id, so it never
/// rejoins and is never counted again once its entry expires, yet every loop of the host would go on working under its
/// identity: claiming and renewing work, writing at write versions it no longer advances, and serving requests nobody in
/// the fleet accounts for. Stopping is what a restart would decide anyway: the new incarnation either joins once the
/// other has gone, or refuses to start as a live duplicate. It records why in
/// <see cref="ClusterMembershipHostStop"/> first, so the host app exits non-zero and a supervisor restarts it. A member
/// that only lapsed, and so rejoins as a new incarnation, keeps the host running; what it must not do meanwhile, each
/// loop checks for itself.
/// </para>
/// </remarks>
internal sealed class EfClusterMembershipLifecycle(
    EfClusterMembership member,
    TimeSpan heartbeatInterval,
    TimeSpan cleanupInterval,
    TimeProvider clock,
    IHostApplicationLifetime? lifetime,
    ClusterMembershipHostStop hostStop,
    ILogger<EfClusterMembershipLifecycle> logger) : IHostedLifecycleService, IAsyncDisposable, IDisposable
{
    private static readonly TimeSpan StopReportLimit = TimeSpan.FromSeconds(2);

    private readonly CancellationTokenSource _stopping = new();
    private Task? _heartbeats;

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                await member.JoinAsync(cancellationToken);
                break;
            }
            catch (ClusterMembershipJoinRefusedException)
            {
                await Task.Delay(heartbeatInterval, clock, cancellationToken);
            }
            catch (ClusterMembershipDuplicateHostIdException)
            {
                // Whoever starts this service may try a failed start again. A host id that another live process holds is no
                // reason to wait: it takes other settings.
                StopHost(new MemberLapse(MemberLapseReason.DuplicateHostId, clock.GetUtcNow()));
                throw;
            }
        }

        _heartbeats = HeartbeatAsync(_stopping.Token);
    }

    public Task StartedAsync(CancellationToken cancellationToken) => member.ActivateAsync(cancellationToken);

    public Task StoppingAsync(CancellationToken cancellationToken) => ReportStopAsync(member.DrainAsync, "stops", cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StoppedAsync(CancellationToken cancellationToken)
    {
        await StopHeartbeatsAsync();
        await ReportStopAsync(member.LeaveAsync, "left the cluster", cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await StopHeartbeatsAsync();
        _stopping.Dispose();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <summary>
    /// Tells the other hosts about the stop. They find out by themselves when the membership expires, so a store that fails
    /// must not fail the stop, and one that doesn't answer must not use the time that the host's work needs.
    /// </summary>
    private async Task ReportStopAsync(Func<CancellationToken, Task> report, string what, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(StopReportLimit);
        try
        {
            await report(limit.Token).WaitAsync(limit.Token);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "This host could not report that it {What}. The other hosts find out when its membership expires.", what);
        }
    }

    private async Task HeartbeatAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(heartbeatInterval, clock);
        var lastCleanup = clock.GetUtcNow();
        try
        {
            while (await timer.WaitForNextTickAsync(stopping))
            {
                try
                {
                    await member.HeartbeatAsync(stopping);
                    if (StopIfDisplaced())
                        return;
                    if (clock.GetUtcNow() - lastCleanup >= cleanupInterval)
                    {
                        lastCleanup = clock.GetUtcNow();
                        await member.CleanupAsync(stopping);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !stopping.IsCancellationRequested)
                {
                    // Never let one failure end the loop: a member whose heartbeats stopped would lapse without a cause.
                    logger.LogWarning(exception, "Cluster membership heartbeat or cleanup failed; the next heartbeat follows in {Interval}.", heartbeatInterval);
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Cancellation on shutdown is the normal exit, not a failure.
            logger.LogDebug("Cluster membership heartbeat loop stopped because the host is stopping.");
        }
    }

    /// <summary>
    /// Stops the host, and with it this loop, once the member has concluded that another process holds its host id: it was
    /// displaced, or found a live duplicate when it tried to rejoin. Returns whether it did.
    /// </summary>
    private bool StopIfDisplaced()
    {
        var standing = member.GetLocalStanding();
        if (standing.Lapse is not { Reason: MemberLapseReason.Displaced or MemberLapseReason.DuplicateHostId } lapse)
            return false;

        logger.LogCritical(
            "Cluster member {Member} was displaced ({Reason}): another process holds host id {HostId}, so this one never rejoins the fleet. " +
            "The host stops, so nothing goes on working under an identity the fleet no longer counts; start it again under a host id of its own, " +
            "or after the other process has stopped.",
            standing.Identity, lapse.Reason, standing.Identity.HostId);
        StopHost(lapse);
        return true;
    }

    private void StopHost(MemberLapse lapse)
    {
        hostStop.Record(lapse);
        if (lifetime is null)
            logger.LogCritical("Cluster member {Member} has no host lifetime to stop; its host keeps running until it is stopped.", member.GetLocalStanding().Identity);
        else
            lifetime.StopApplication();
    }

    private async Task StopHeartbeatsAsync()
    {
        if (!_stopping.IsCancellationRequested)
            await _stopping.CancelAsync();
        if (_heartbeats is { } heartbeats)
            await heartbeats;
    }
}
