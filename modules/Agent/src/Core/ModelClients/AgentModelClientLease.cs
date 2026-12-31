using Microsoft.Extensions.AI;

namespace Elsa.Agent.Core.ModelClients;

/// <summary>A transient owned client and options. It is never serialized into workflow or journal state.</summary>
public sealed class AgentModelClientLease(
    IChatClient client,
    ChatOptions options,
    string capabilitiesFingerprint,
    int connectionVersion,
    IAsyncDisposable? ownedScope = null) : IAsyncDisposable
{
    private int _disposed;

    public IChatClient Client { get; } = client ?? throw new ArgumentNullException(nameof(client));
    public ChatOptions Options { get; } = options ?? throw new ArgumentNullException(nameof(options));
    public string CapabilitiesFingerprint { get; } = capabilitiesFingerprint;
    public int ConnectionVersion { get; } = connectionVersion;

    /// <summary>True only when this lease invokes the supplied authority before every physical model request.</summary>
    public bool EnforcesDispatchAuthority { get; init; }

    /// <summary>True only when the client validates its streaming terminal and refusal signals.</summary>
    public bool SupportsStreaming { get; init; }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { Client.Dispose(); }
        finally
        {
            if (ownedScope is not null) await ownedScope.DisposeAsync();
        }
    }
}
