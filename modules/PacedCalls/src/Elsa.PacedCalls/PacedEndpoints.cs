using Elsa.PacedCalls.Core;

namespace Elsa.PacedCalls;

/// <summary>The endpoints of this host.</summary>
public sealed class PacedEndpoints
{
    private readonly Dictionary<string, LocalEndpoint> _endpoints;

    internal PacedEndpoints(IEnumerable<PacedEndpointRegistration> registrations) =>
        _endpoints = registrations.ToDictionary(registration => registration.Endpoint.Name, registration => new LocalEndpoint(registration), StringComparer.Ordinal);

    internal IReadOnlyCollection<LocalEndpoint> All => _endpoints.Values;
    internal LocalEndpoint? Find(string name) => _endpoints.GetValueOrDefault(name);
}

/// <summary>An endpoint, with a signal that lets this host look for a call at once instead of at its next round.</summary>
internal sealed class LocalEndpoint(PacedEndpointRegistration registration)
{
    private readonly SemaphoreSlim _signal = new(0);

    public PacedEndpoint Endpoint => registration.Endpoint;
    public Type Handler => registration.Handler;

    public void Wake() => _signal.Release();

    public async Task WaitAsync(TimeSpan longest, CancellationToken cancellationToken)
    {
        await _signal.WaitAsync(longest, cancellationToken);
        // One look finds everything that several signals are about.
        while (_signal.Wait(0, CancellationToken.None)) { }
    }
}
