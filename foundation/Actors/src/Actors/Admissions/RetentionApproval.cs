using Elsa.Actors.Durable;
using System.Security.Cryptography;
using System.Text;
using Elsa.Actors.Storage;
using Elsa.Actors.Core;

namespace Elsa.Actors.Admissions;

/// <summary>
/// Seals the receipt with which a manager confirms a change of one tenant's retention windows. It confirms the windows,
/// not the number of runs in the quote: runs keep ending, so that number has grown by the time the receipt is used.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class RetentionApproval(string tenant, string type, ActorIssuer issuer)
{
    private readonly FoundationReadCursor cursor = new(HMACSHA256.HashData(issuer.Key, "elsa/retention-confirmation/1"u8));

    public string Seal(long revision, ActorRetentionWindows proposed) => cursor.Seal(Change(revision, proposed), []);

    /// <summary>Whether <paramref name="receipt"/> confirms this change of the policy at <paramref name="revision"/>.</summary>
    public bool Confirms(string? receipt, long revision, ActorRetentionWindows proposed) =>
        cursor.TryOpen(Change(revision, proposed), receipt, []);

    private byte[] Change(long revision, ActorRetentionWindows proposed) => Encoding.UTF8.GetBytes(DurableKeyJson.Write(new
    {
        Tenant = tenant, Type = type, Revision = revision,
        Finished = proposed.Finished?.Ticks, Cancelled = proposed.Cancelled?.Ticks, Faulted = proposed.Faulted?.Ticks
    }));
}
