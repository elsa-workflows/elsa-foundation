namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

internal static class Check
{
    /// <summary>Prints what was expected, or ends the check with it.</summary>
    internal static void That(bool condition, string expectation)
    {
        if (!condition) throw new InvalidOperationException(expectation);
        Console.WriteLine($"ok {expectation}");
    }
}
