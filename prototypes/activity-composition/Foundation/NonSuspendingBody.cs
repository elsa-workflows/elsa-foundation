using Elsa.Workflows.Design.Validations.Core.Models;

namespace Innovation.ActivityComposition.Foundation;

/// <summary>A test policy for a strict slot. Passing this check alone cannot establish transaction safety.</summary>
public static class NonSuspendingBody
{
    public static ValidationError? Validate(IReadOnlyDictionary<string, Assessment> results)
    {
        var wait = results[MaySuspend.Id];
        if (wait.Effective == Answer.No) return null;
        if (wait.Effective == Answer.Unknown && wait.HasConflict)
            return new(wait.Evidence.First(item => item.Conflict).Path,
                "Composition/ConflictingSuspension", "Resolve the conflicting suspension declarations.");
        var source = wait.Evidence.First(item => item.Fact.Value == wait.Effective);
        return wait.Effective == Answer.Yes
            ? new(source.Path, "Composition/MaySuspend", $"This body may suspend. {source.Fact.Reason}")
            : new(source.Path, "Composition/UnknownSuspension", $"Cannot rule out suspension. {source.Fact.Reason}");
    }
}
