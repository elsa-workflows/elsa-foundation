using System.Reflection;
using Elsa.Actors.Durable;
using Xunit;

namespace Elsa.Actors.Tests.Durable;

public sealed class TurnCommandTests
{
    /// <summary>
    /// A store handles every kind of command by its type and refuses the rest. That only holds while no code outside the engine
    /// and its friend assemblies can add a kind, and no kind can be derived from.
    /// </summary>
    [Fact]
    public void The_kinds_of_command_are_a_closed_set()
    {
        var types = typeof(TurnCommand).Assembly.GetTypes().Where(type => type.IsAssignableTo(typeof(TurnCommand))).ToLookup(type => type.IsAbstract);
        var (bases, kinds) = (types[true], types[false]);

        Assert.Contains(typeof(TurnCommand), bases);
        Assert.All(bases.SelectMany(type => type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)),
            constructor => Assert.True(constructor.IsFamilyAndAssembly, $"Only the engine and its friend assemblies may derive from {constructor.DeclaringType!.Name}."));
        Assert.NotEmpty(kinds);
        Assert.All(kinds, kind => Assert.True(kind.IsSealed, $"{kind.Name} must be sealed."));
    }
}
