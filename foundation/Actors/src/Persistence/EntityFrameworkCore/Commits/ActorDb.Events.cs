using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>Event data for the host's dispatch rows. The provider owns the ticket and the fence.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record PublicationInfo(string Id, InstanceRef Target, string QualifiedKey, string EventId, Guid Incarnation,
    string Occurrence, PublicationAuthor? Author, bool Initial, (string? Text, bool Escaped) Payload);

[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record PublicationAuthor(string Tenant, long KeepFor, long? AcceptedAt);

public abstract partial class ActorDb
{
    protected internal virtual Task<SubscriptionRow[]> NewWaitsAsync(SubscriptionRow[] proposed, CancellationToken token) =>
        throw new NotSupportedException();

    protected internal virtual Task CaptureWaitsAsync(IReadOnlyList<SubscriptionRow> added, long now, CancellationToken token) =>
        throw new NotSupportedException();

    protected internal virtual Task<string?> ReadBridgeTenantAsync(CancellationToken token) => throw new NotSupportedException();

    protected internal virtual Task<(int Count, long Bytes)> StageMatchesAsync(DbContext context, string tenant, PublicationInfo ticket,
        int available, long bytes, CancellationToken token) => throw new NotSupportedException();

    protected internal virtual void CaptureAuthored(DbContext context, string tenant, string reference, int partition, PublicationInfo ticket) =>
        throw new NotSupportedException();

    protected internal virtual bool KeepAuthored(DbContext context, PublicationInfo ticket) => throw new NotSupportedException();

    protected internal virtual Task<bool> DeliverPageAsync(DbContext context, PublicationInfo ticket, CancellationToken token) =>
        throw new NotSupportedException();

    protected internal virtual Task<bool> MarkDeadLetterAsync(DbContext context, PublicationInfo ticket, CancellationToken token) =>
        throw new NotSupportedException();

    protected internal virtual Task DiscardMatchesAsync(DbContext context, string occurrence, CancellationToken token) =>
        throw new NotSupportedException();
}
