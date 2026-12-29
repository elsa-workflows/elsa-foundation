using System.Reflection;
using Elsa.Workflows.Engine.Durable;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Durable;

public sealed class TurnCommandTests
{
    /// <summary>
    /// A store handles every kind of command by its type and refuses the rest. That only holds while no code outside the engine
    /// and its friend assemblies can add a kind, and no kind can be derived from.
    /// </summary>
    [Fact]
    public void The_kinds_of_command_are_a_closed_set()
    {
        var command = typeof(TurnCommand);
        var kinds = command.Assembly.GetTypes().Where(type => type.IsSubclassOf(command)).ToList();

        Assert.True(command.IsAbstract);
        Assert.All(command.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic),
            constructor => Assert.True(constructor.IsFamilyAndAssembly, "Only the engine and its friend assemblies may derive from TurnCommand."));
        Assert.NotEmpty(kinds);
        Assert.All(kinds, kind => Assert.True(kind.IsSealed, $"{kind.Name} must be sealed."));
    }
}
