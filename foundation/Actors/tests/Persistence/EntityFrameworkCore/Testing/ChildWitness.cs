namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>The stored child notice and the number of children that fit in a single cascade page.</summary>
public static class ChildWitness
{
    public const string ChildFinished = Kinds.ChildFinished;
    public const int CascadePageLimit = CascadeProtocol.PageLimit;
}
