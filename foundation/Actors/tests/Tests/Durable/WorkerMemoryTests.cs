using System.Reflection;
using Elsa.Actors.Addressing;
using Elsa.Actors.Durable;
using Elsa.Actors.Inbox;
using Elsa.Actors.Instances;
using Elsa.Actors.Jobs;
using Elsa.Actors.Partitions;
using Xunit;

namespace Elsa.Actors.Tests.Durable;

public sealed class WorkerMemoryTests
{
    /// <summary>
    /// A reset replaces the Worker's memory, so code that kept a reference to it would go on working on a period of
    /// ownership that has ended. A field of that type anywhere else is such a reference: a part that stores it, a
    /// lambda that captures it, or an async method that carries it over an await. In a Debug build the compiler also
    /// makes a field of a local that an async method does not carry over an await, so write <c>_memory.X</c> there.
    /// The test sees a field of exactly this type. It does not see the memory behind another type (a list of them, a
    /// delegate, <c>object</c>), one of the memory's collections kept on its own, or a local that a method without an
    /// await keeps across a reset.
    /// </summary>
    [Fact]
    public void Only_the_Worker_keeps_a_reference_to_its_memory() =>
        Assert.Equal(typeof(Worker), Assert.Single(FieldsOfType(typeof(WorkerMemory))).DeclaringType);

    /// <summary>
    /// The poll's progress is a part of the memory and ends with it. So only the memory keeps a reference to it, and
    /// the Worker reaches it through its memory at each use. The test sees and misses what the test above does.
    /// </summary>
    [Fact]
    public void Only_the_memory_keeps_a_reference_to_its_poll_progress() =>
        Assert.Equal(typeof(WorkerMemory), Assert.Single(FieldsOfType(typeof(PollProgress))).DeclaringType);

    /// <summary>
    /// The messages held are a part of the memory and end with it, like the poll's progress. The test sees and misses
    /// what the first test does.
    /// </summary>
    [Fact]
    public void Only_the_memory_keeps_a_reference_to_its_held_deliveries() =>
        Assert.Equal(typeof(WorkerMemory), Assert.Single(FieldsOfType(typeof(HeldDeliveries))).DeclaringType);

    /// <summary>
    /// The instances in memory are a part of the memory and end with it, like the poll's progress. The test sees and
    /// misses what the first test does.
    /// </summary>
    [Fact]
    public void Only_the_memory_keeps_a_reference_to_its_instances() =>
        Assert.Equal(typeof(WorkerMemory), Assert.Single(FieldsOfType(typeof(InstanceCache))).DeclaringType);

    /// <summary>
    /// The job handover is a part of the memory too, with one exception that is meant: a job keeps the handover of the
    /// period it began in over its whole run (<c>Worker.DriveJob</c>), so that a job which outlives a reset cannot
    /// publish to the next period. That is the one field outside the memory, in a class the compiler makes for that
    /// method. The test sees and misses what the first test does.
    /// </summary>
    [Fact]
    public void Only_the_memory_and_a_running_job_keep_a_reference_to_the_job_handover()
    {
        var fields = FieldsOfType(typeof(JobHandover)).ToList();

        Assert.Equal(typeof(WorkerMemory), Assert.Single(fields, field => field.DeclaringType!.DeclaringType is null).DeclaringType);
        var kept = Assert.Single(fields, field => field.DeclaringType!.DeclaringType is not null);
        Assert.Equal(typeof(Worker), kept.DeclaringType!.DeclaringType);
        Assert.True(kept.DeclaringType.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false));
    }

    /// <summary>The memory is given the Worker's clock and its counter of observations, in that order, and hands both to the job handover.</summary>
    [Fact]
    public void The_job_handover_reads_the_clock_and_takes_the_numbers_the_memory_was_given()
    {
        var memory = new WorkerMemory(new Dictionary<string, int>(), Flaw.None, () => 7_000, () => 12);
        var ticket = new Delivery(new Message("charge", new InstanceRef("orders/1"), Kinds.Job).AsIssued(), seq: 1) { Ticket = true, Key = "charge" };

        Assert.True(memory.JobHandover.Publish(ticket, new Slot(), default, result: null, deadline: null));

        Assert.True(memory.JobHandover.TryReceive(out var received));
        Assert.Equal((7_000, 12), (received.At, received.Order));
    }

    private static IEnumerable<FieldInfo> FieldsOfType(Type type)
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        return typeof(Worker).Assembly.GetTypes().SelectMany(declaring => declaring.GetFields(all)).Where(field => field.FieldType == type);
    }
}
