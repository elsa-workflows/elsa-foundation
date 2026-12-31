namespace Elsa.Connections.Core.Persistence;

/// <summary>Describes the store for connection metadata. Credentials have their own storage contract.</summary>
/// <param name="Provider">The configured backend identifier, without its connection string.</param>
/// <param name="IsDurable">Whether the selected backend retains connection metadata across a host restart.</param>
public sealed record ConnectionStoreCapabilities(string Provider, bool IsDurable);
