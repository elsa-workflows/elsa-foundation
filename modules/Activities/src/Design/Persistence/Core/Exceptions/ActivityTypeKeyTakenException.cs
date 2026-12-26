namespace Elsa.Activities.Design.Persistence.Core.Exceptions;

/// <summary>Thrown when a new activity asks for a type key that another activity its tenant can see already has.</summary>
public sealed class ActivityTypeKeyTakenException(string activityTypeKey)
    : InvalidOperationException($"An activity with the type key '{activityTypeKey}' already exists.")
{
    public string ActivityTypeKey { get; } = activityTypeKey;
}
