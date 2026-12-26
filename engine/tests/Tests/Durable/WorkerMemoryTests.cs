using System.Reflection;
using Elsa.Workflows.Engine.Durable;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Durable;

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
    public void Only_the_Worker_keeps_a_reference_to_its_memory()
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        var holder = Assert.Single(typeof(Worker).Assembly.GetTypes()
            .SelectMany(type => type.GetFields(all))
            .Where(field => field.FieldType == typeof(WorkerMemory)));

        Assert.Equal(typeof(Worker), holder.DeclaringType);
    }
}
