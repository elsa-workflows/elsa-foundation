namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>The store's refusal of a turn it cannot persist without dropping effects, and of a self or job row it cannot decode.</summary>
internal sealed class RootShapeRefusal() : NotSupportedException("The root owner cannot persist this batch without dropping effects.");
