namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

public static class Check
{
    /// <summary>Prints what was expected, or ends the check with it.</summary>
    public static void That(bool condition, string expectation)
    {
        if (!condition) throw new InvalidOperationException(expectation);
        Console.WriteLine($"ok {expectation}");
    }
}
