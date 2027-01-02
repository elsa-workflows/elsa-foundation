namespace Elsa.Workflows.Design.Core.Composition;

/// <summary>Optional structure handler contract. Return null if child execution is unknown.</summary>
public interface IActivityExecutionProjection
{
    IReadOnlyList<Occurrence>? ParticipatingChildren(Occurrence parent);
}
