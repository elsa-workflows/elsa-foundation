using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Elsa.Workflows.Runtime.Core.Exceptions;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>Turns a caller's Execute idempotency key into the kernel operation id of its start.</summary>
/// <remarks>
/// The operation id is scoped to the tenant and the started artifact, so one caller's key can neither collide with nor
/// probe another tenant's or another workflow's start. The kernel deduplicates the operation id for its receipt window.
/// </remarks>
internal static class KernelStartIdempotency
{
    internal const int MaxKeyLength = 128;
    internal const string InvalidKeyReason = "InvalidIdempotencyKey";
    internal const string ConflictReason = "IdempotencyKeyConflict";
    internal const string RequiresDurableStartReason = "IdempotencyKeyRequiresDurableStart";
    private const string Prefix = "execute-key/1:";

    /// <summary>Refuses a key that is empty, longer than <see cref="MaxKeyLength"/>, or not visible ASCII.</summary>
    internal static void Validate(string? key)
    {
        if (key is null || IsValid(key)) return;
        throw new WorkflowExecutableStartRejectedException(WorkflowExecutableStartRejectionCategory.Input, InvalidKeyReason,
            $"The idempotency key must be 1 to {MaxKeyLength} visible ASCII characters (no spaces or control characters).");
    }

    internal static bool IsValid(string key) => key.Length is >= 1 and <= MaxKeyLength && key.All(c => c is >= '!' and <= '~');

    /// <summary>The operation id for this tenant, artifact and valid key.</summary>
    internal static string OperationId(string tenant, string artifactId, string key)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        ArgumentException.ThrowIfNullOrEmpty(artifactId);
        if (!IsValid(key)) throw new ArgumentException("The idempotency key is invalid.", nameof(key));
        // Length-prefix each part so no tenant, artifact and key can be spelled to equal another triple.
        var scoped = string.Create(CultureInfo.InvariantCulture,
            $"{tenant.Length}:{tenant}\n{artifactId.Length}:{artifactId}\n{key}");
        return Prefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scoped)));
    }
}
