namespace Elsa.Activities.Http.Endpoints;

/// <summary>The explicitly configured public workflow HTTP mount, when available.</summary>
public sealed record WorkflowHttpAddressResponse(string? PublicBaseUrl);
