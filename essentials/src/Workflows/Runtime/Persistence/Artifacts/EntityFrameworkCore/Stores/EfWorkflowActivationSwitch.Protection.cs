using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores.EfRuntimeOperationalStoreSupport;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

/// <summary>
/// Keeps the executable protection rows (#6350) in the switch's commit: the artifact an operation switches on gets an
/// open row, and the artifact it switches off is stamped superseded once no other slot of the scope serves it. A refused
/// or rolled-back switch therefore leaves the rows as they were.
/// </summary>
public sealed partial class EfWorkflowActivationSwitch
{
    /// <summary>Opens the protection of the artifact <paramref name="activationId"/> serves; that artifact, or <see langword="null"/> without a source reference.</summary>
    private async ValueTask<string?> StageProtectAsync(string scope, string activationId, CancellationToken cancellationToken)
    {
        if (await StageArtifactOfAsync(scope, activationId, cancellationToken) is not { } artifactId)
            return null;
        var now = _timeProvider.GetUtcNow().UtcTicks;
        var row = await EfRuntimeKernelExecutableProtections.StageFindAsync(_context, scope, artifactId, cancellationToken);
        if (row is null)
            _context.KernelExecutableProtections.Add(EfRuntimeKernelExecutableProtections.Create(_context, scope, artifactId, now));
        else if (row.SupersededAtUtcTicks is not null || row.ReleasedAtUtcTicks is not null)
        {
            row.ActivatedAtUtcTicks = now;
            row.SupersededAtUtcTicks = null;
            row.ReleasedAtUtcTicks = null;
            EfRuntimeKernelExecutableProtections.Touch(_context, row);
        }
        return artifactId;
    }

    /// <summary>
    /// Stamps the open protection of the artifact <paramref name="activationId"/> served as superseded, unless the slot
    /// <paramref name="slotId"/> now serves it as <paramref name="stillServed"/> or another slot of the scope serves it.
    /// </summary>
    private async ValueTask StageSupersedeAsync(string scope, string activationId, string slotId, string? stillServed, CancellationToken cancellationToken)
    {
        if (await StageArtifactOfAsync(scope, activationId, cancellationToken) is not { } artifactId ||
            StringComparer.Ordinal.Equals(artifactId, stillServed))
            return;
        var row = await EfRuntimeKernelExecutableProtections.StageFindAsync(_context, scope, artifactId, cancellationToken);
        if (row is not { SupersededAtUtcTicks: null, ReleasedAtUtcTicks: null } ||
            await IsServedByAnotherSlotAsync(scope, artifactId, slotId, cancellationToken))
            return;
        row.SupersededAtUtcTicks = _timeProvider.GetUtcNow().UtcTicks;
        EfRuntimeKernelExecutableProtections.Touch(_context, row);
    }

    /// <summary>Records in the staged slot row which artifact was unpublished from it, so that a restore still finds it.</summary>
    private async ValueTask StageUnpublishedAsync(string scope, string activationId, string slotId, CancellationToken cancellationToken)
    {
        if (await StageArtifactOfAsync(scope, activationId, cancellationToken) is not { } artifactId) return;
        var slotHash = Hash(slotId);
        _context.WorkflowActivationSlots.Local.Single(row => row.SlotIdHash == slotHash).UnpublishedArtifactIdHash = Hash(artifactId);
    }

    /// <summary>The artifact of the activation's own published source reference, read in the transaction.</summary>
    private async ValueTask<string?> StageArtifactOfAsync(string scope, string activationId, CancellationToken cancellationToken)
    {
        var referenceId = WorkflowActivationReferenceIdentity.Create(activationId);
        var (scopeHash, scopeKey, idHash, encodedId) = (Hash(scope), Encode(scope), Hash(referenceId), Encode(referenceId));
        var published = nameof(WorkflowExecutableReferenceScope.Published);
        var row = await _context.WorkflowExecutableSourceReferences.AsNoTracking()
            .Where(x => x.ScopeKeyHash == scopeHash && x.ScopeKey == scopeKey && x.SourceReferenceIdHash == idHash &&
                        x.SourceReferenceId == encodedId && x.Scope == published)
            .Select(x => new { x.ArtifactId, x.ArtifactIdHash })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null) return null;
        string artifactId;
        try { artifactId = Decode(row.ArtifactId); }
        catch (InvalidOperationException error) { throw Mismatch(error); }
        return row.ArtifactIdHash == Hash(artifactId) ? artifactId : throw Mismatch(null);

        static InvalidDataException Mismatch(Exception? cause) =>
            new("The activation's source reference does not match its artifact identity.", cause);
    }

    /// <summary>
    /// Whether a slot of the scope other than <paramref name="slotId"/> serves an activation whose published source is
    /// <paramref name="artifactId"/>. The Serializable transaction holds what it reads, so a concurrent switch of such a
    /// slot makes one of the two commits retry.
    /// </summary>
    private async ValueTask<bool> IsServedByAnotherSlotAsync(string scope, string artifactId, string slotId, CancellationToken cancellationToken)
    {
        var (scopeHash, scopeKey, artifactHash, encodedArtifact) = (Hash(scope), Encode(scope), Hash(artifactId), Encode(artifactId));
        var published = nameof(WorkflowExecutableReferenceScope.Published);
        var references = await _context.WorkflowExecutableSourceReferences.AsNoTracking()
            .Where(x => x.ScopeKeyHash == scopeHash && x.ScopeKey == scopeKey && x.ArtifactIdHash == artifactHash &&
                        x.ArtifactId == encodedArtifact && x.Scope == published)
            .Select(x => x.SourceReferenceId)
            .ToArrayAsync(cancellationToken);
        var activations = references.Select(id => WorkflowActivationReferenceIdentity.ActivationIdOf(Decode(id))).OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        if (activations.Count == 0) return false;
        var hashes = activations.Select(Hash).ToArray();
        var encodedSlot = Encode(slotId);
        var serving = await _context.WorkflowActivationSlots.AsNoTracking()
            .Where(x => x.ScopeKeyHash == scopeHash && x.ScopeKey == scopeKey && x.SlotId != encodedSlot &&
                        x.ActiveActivationIdHash != null && hashes.Contains(x.ActiveActivationIdHash))
            .Select(x => x.ActiveActivationId)
            .ToArrayAsync(cancellationToken);
        return serving.OfType<string>().Any(id => activations.Contains(Decode(id)));
    }
}
