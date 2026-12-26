namespace Elsa.Endurance.Scenarios;

/// <summary>The request of a workflow that the Execute API starts.</summary>
internal sealed record OrderRequest(string Order);

/// <summary>The request of a workflow that a trigger starts, which reads what it needs from the trigger.</summary>
internal sealed record NoRequest;
