namespace Elsa.Activities.Http.Address;

/// <summary>The explicitly configured public workflow HTTP mount, when available.</summary>
internal sealed record WorkflowHttpAddressResponse(string? PublicBaseUrl);
