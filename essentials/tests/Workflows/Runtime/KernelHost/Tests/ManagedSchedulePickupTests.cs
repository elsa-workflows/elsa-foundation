using System.Text.Json;
using Elsa.Workflows.Runtime.KernelHost.TestSupport;
using Kernel.Foundation.Contracts;
using Kernel.WorkflowActor;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class ManagedSchedulePickupTests
{
    // Replacement clears Due. Restore still returns the exact job until its original authority settles it.
    [Theory]
    [InlineData(true, false, 0, true)]
    [InlineData(true, false, 1000, false)]
    [InlineData(true, false, 1001, false)]
    [InlineData(true, true, 0, false)]
    [InlineData(true, true, 1000, false)]
    [InlineData(false, false, 1000, true)]
    [InlineData(false, false, 0, false)]
    [InlineData(false, true, 1000, false)]
    public void Only_the_active_due_or_the_exact_replaced_job_can_be_picked_up(
        bool superseded, bool stopped, long due, bool eligible)
    {
        var actor = new ScheduleActor(null, new NoAcceptance());
        var header = new ActorHeader(new("schedule"), actor.Type, "tenant", ActorStatus.Running, null, null, null,
            JsonSerializer.Serialize(new ScheduleHeader(new(RecurringSchedule.Interval, "PT1S"), "scheduled", 2)
                { Authority = "current" }), new Dictionary<string, string>());
        var offer = new ScheduleOccurrence(header.Tenant, header.Ref, 3, "timer", 1000, 61000, "original");
        var state = JsonSerializer.Serialize(new
        {
            Revision = 2, Due = due, Stopped = stopped, ArmGeneration = offer.ArmGeneration,
            Pending = new { Arguments = JsonSerializer.Serialize(offer), Deadline = offer.OfferUntilUnixMilliseconds, Superseded = superseded }
        });
        var job = Assert.Single(actor.RestoreWaits(header, state).Jobs);
        Assert.Equal(offer.OfferUntilUnixMilliseconds, job.Deadline);
        Assert.Equal(eligible ? offer : null, PrototypeScheduleServing.ReadPendingOffer(actor, header, job, state));
        Assert.Null(PrototypeScheduleServing.ReadPendingOffer(actor, header, job with { Deadline = job.Deadline + 1 }, state));
        Assert.Null(PrototypeScheduleServing.ReadPendingOffer(actor, header, job with { Arguments = job.Arguments + " " }, state));
    }

    private sealed class NoAcceptance : IScheduleOccurrenceAcceptor
    {
        public ValueTask<bool> TryAcceptAsync(ScheduleOccurrence occurrence, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Reading a queued occurrence cannot admit a workflow.");
    }
}
