using System.Security.Cryptography;
using System.Text;
using Kernel.Durable;
using Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    /// <summary>
    /// Seals the receipt with which a manager confirms a change of one tenant's retention windows. It confirms the windows,
    /// not the number of runs in the quote: runs keep ending, so that number has grown by the time the receipt is used.
    /// </summary>
    internal sealed class RetentionApproval(string tenant, string type, byte[] issuerKey)
    {
        private readonly FoundationReadCursor cursor = new(HMACSHA256.HashData(issuerKey, "elsa/retention-confirmation/1"u8));

        internal string Seal(long revision, ActorRetentionWindows proposed) => cursor.Seal(Change(revision, proposed), []);

        /// <summary>Whether <paramref name="receipt"/> confirms this change of the policy at <paramref name="revision"/>.</summary>
        internal bool Confirms(string? receipt, long revision, ActorRetentionWindows proposed) =>
            cursor.TryOpen(Change(revision, proposed), receipt, []);

        private byte[] Change(long revision, ActorRetentionWindows proposed) => Encoding.UTF8.GetBytes(DurableKeyJson.Write(new
        {
            Tenant = tenant, Type = type, Revision = revision,
            Finished = proposed.Finished?.Ticks, Cancelled = proposed.Cancelled?.Ticks, Faulted = proposed.Faulted?.Ticks
        }));
    }
}
