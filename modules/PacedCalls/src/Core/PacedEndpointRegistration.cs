namespace Elsa.PacedCalls.Core;

/// <summary>An endpoint of this host, and the <see cref="IPacedCallHandler"/> that sends its calls.</summary>
public sealed record PacedEndpointRegistration(PacedEndpoint Endpoint, Type Handler);
