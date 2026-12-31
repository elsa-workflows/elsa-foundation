using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

/// <summary>Whether publications and runs hold an executable, in any scope.</summary>
internal static class HeldExecutables
{
    /// <summary>Whether a caller or a run holds a pin on the executable.</summary>
    public static Task<bool> IsPinnedAsync(this RuntimeDbContext context, string artifactId, CancellationToken cancellationToken = default)
    {
        var hash = EfRelationalIdentity.Hash(artifactId);
        return context.EngineExecutablePins.AnyAsync(row => row.ArtifactIdHash == hash, cancellationToken);
    }

    /// <summary>
    /// Whether a pin, a protection that is not released yet, an event registration or an open schedule occurrence names the executable.
    /// False does not mean that it can be deleted: the cleanup of unused executables checks more than these.
    /// </summary>
    public static async Task<bool> IsHeldAsync(this RuntimeDbContext context, string artifactId, CancellationToken cancellationToken = default)
    {
        var (hash, encoded) = (EfRelationalIdentity.Hash(artifactId), EfRelationalIdentity.Encode(artifactId));
        return await context.IsPinnedAsync(artifactId, cancellationToken) ||
            await context.EngineExecutableProtections.AnyAsync(row => row.ArtifactIdHash == hash && row.ReleasedAtUtcTicks == null, cancellationToken) ||
            await context.EngineEventPublications.AnyAsync(row => row.ArtifactId == artifactId, cancellationToken) ||
            await context.EngineScheduleOccurrences.AnyAsync(row => row.ArtifactId == encoded && row.RetiredAtUtcTicks == null, cancellationToken);
    }
}
