using System.Reflection;
using Elsa.Actors.Durable;
using Elsa.Actors.Inbox;
using Elsa.Actors.Instances;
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

    private static IEnumerable<FieldInfo> FieldsOfType(Type type)
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        return typeof(Worker).Assembly.GetTypes().SelectMany(declaring => declaring.GetFields(all)).Where(field => field.FieldType == type);
    }
}
