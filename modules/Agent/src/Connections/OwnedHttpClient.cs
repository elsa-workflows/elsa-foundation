namespace Elsa.Agent.Connections;

/// <summary>Disposes the HTTP client together with the lease that uses it.</summary>
internal sealed class OwnedHttpClient(HttpClient client) : IAsyncDisposable
{
    public ValueTask DisposeAsync() { client.Dispose(); return ValueTask.CompletedTask; }
}
