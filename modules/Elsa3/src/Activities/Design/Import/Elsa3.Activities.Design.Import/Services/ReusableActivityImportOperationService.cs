using System.Security.Cryptography;
using System.Text.Json;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Primitives.Exceptions;
using Elsa3.Activities.Design.Import.Contracts;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa3.Activities.Design.Import.Services;

public sealed class ReusableActivityImportOptions
{
    public long MaximumUploadBytes { get; set; } = 16 * 1024 * 1024;
    public long MaximumExpandedBytes { get; set; } = 32 * 1024 * 1024;
    public int MaximumArchiveEntries { get; set; } = 2_000;
    public int MaximumSourceVersions { get; set; } = 20_000;
    public int DefaultPageSize { get; set; } = 100;
    public int MaximumPageSize { get; set; } = 500;
    public TimeSpan CollectionLifetime { get; set; } = TimeSpan.FromHours(24);

    /// <summary>How often the recurring sweep deletes collection uploads whose lifetime has run out.</summary>
    public TimeSpan ExpiredCollectionSweepInterval { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>The most expired collection uploads one sweep deletes in one persistence scope.</summary>
    public int ExpiredCollectionSweepBatchSize { get; set; } = 100;
}

/// <summary>
/// The Elsa 3 import's operation service. It owns the retention of an upload: the stored collection holds the
/// uploaded document verbatim, literal credentials included, so it lives until its apply is decided or its lifetime
/// runs out, whichever comes first, and is then deleted from the import ledger. The store only removes rows.
/// </summary>
/// <remarks>
/// A replay and a status read return the stored receipt with each imported reusable version's publication state read
/// live from <paramref name="publications"/> (spec 246 R-6). The upload is gone by then, so finishing a partly published
/// import is a new apply of the same export under a new idempotency key: its commit reuses the rows, and its publish
/// phase publishes only the versions still missing.
/// </remarks>
internal sealed class ReusableActivityImportOperationService(
    IReusableActivityImportOperationStore store,
    IReusableActivityCollectionImporter importer,
    IOptions<ReusableActivityImportOptions> options,
    TimeProvider timeProvider,
    ILogger<ReusableActivityImportOperationService> logger,
    IActivityDefinitionVersionPublicationStore? publications = null) : IReusableActivityImportOperationService, IReusableActivityExportFileUpload, IReusableActivityDraftImport
{
    private static readonly JsonSerializerOptions Json = new(Elsa.Serialization.Core.JsonBaseline.Options);
    private readonly ReusableActivityImportOptions _options = ValidateOptions(options.Value);

    internal bool SupportsDraftImport => importer.SupportsDraftImport && store is IImportedActivityDraftReservations;

    /// <inheritdoc />
    public async ValueTask<ReusableActivityImportUploadResult> UploadAsync(
        Stream json,
        long? contentLength,
        ReusableActivityImportAccessScope accessScope,
        IReadOnlyList<string>? alsoAsWorkflow = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(json);
        ValidateAccessScope(accessScope);
        if (!json.CanRead)
            throw new ArgumentException("The Elsa 3 collection stream must be readable.", nameof(json));
        if (contentLength is < 0)
            throw new ReusableActivityImportPayloadException("The Elsa 3 collection content length cannot be negative.");
        if (contentLength > _options.MaximumUploadBytes)
            throw new ReusableActivityImportPayloadException($"The Elsa 3 collection exceeds the {_options.MaximumUploadBytes}-byte upload limit.");

        await using var bounded = new MemoryStream(contentLength is > 0 and <= int.MaxValue ? (int)contentLength.Value : 0);
        var buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                var read = await json.ReadAsync(buffer, cancellationToken);
                if (read == 0)
                    break;
                if (bounded.Length + read > _options.MaximumUploadBytes)
                    throw new ReusableActivityImportPayloadException($"The Elsa 3 collection exceeds the {_options.MaximumUploadBytes}-byte upload limit.");
                await bounded.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ReusableActivityImportPayloadException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new ReusableActivityImportPayloadException("The Elsa 3 collection stream could not be read.", exception);
        }

        Elsa3WorkflowDefinition[] definitions;
        try
        {
            bounded.Position = 0;
            definitions = await JsonSerializer.DeserializeAsync<Elsa3WorkflowDefinition[]>(bounded, Json, cancellationToken)
                          ?? throw new ReusableActivityImportPayloadException("The upload must be a JSON array of Elsa 3 workflow definitions: '[', the definitions separated by commas, ']'.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ReusableActivityImportPayloadException)
        {
            throw;
        }
        catch (JsonException exception)
        {
            throw new ReusableActivityImportPayloadException("The upload is not valid JSON, or it is not a JSON list of Elsa 3 workflow definitions ('[', the definitions separated by commas, ']'). Export the workflow definitions from Elsa 3 again and upload those files.", exception);
        }
        catch (Exception exception)
        {
            throw new ReusableActivityImportPayloadException("The upload is valid JSON, but an entry in it is not an Elsa 3 workflow definition in a form the import reads. Export the workflow definitions from Elsa 3 again and upload those files.", exception);
        }

        if (definitions.Length == 0)
            throw new ReusableActivityImportPayloadException("The upload holds no workflow definition. Upload at least one exported Elsa 3 workflow version.");
        if (definitions.Length > _options.MaximumSourceVersions)
            throw new ReusableActivityImportPayloadException($"The Elsa 3 collection exceeds the {_options.MaximumSourceVersions}-source-version limit.");
        if (definitions.Any(x => x is null))
            throw new ReusableActivityImportPayloadException("The upload holds an empty entry (null) where a workflow definition belongs. Remove that entry and upload again.");

        return await StoreCollectionAsync(definitions, bounded.Length, accessScope, alsoAsWorkflow, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<ReusableActivityImportUploadResult> UploadExportFilesAsync(
        Stream body, string boundary, long? contentLength, ReusableActivityImportAccessScope accessScope,
        IReadOnlyList<string>? alsoAsWorkflow = null, CancellationToken cancellationToken = default)
    {
        ValidateAccessScope(accessScope);
        var batch = new Elsa3ExportFileReader(_options);
        await batch.ReadAsync(body, boundary, contentLength, cancellationToken);
        return await StoreCollectionAsync(batch.Definitions, batch.UploadedBytes, accessScope, alsoAsWorkflow, cancellationToken);
    }

    private async ValueTask<ReusableActivityImportUploadResult> StoreCollectionAsync(
        IReadOnlyList<Elsa3WorkflowDefinition> definitions, long contentLength,
        ReusableActivityImportAccessScope accessScope, IReadOnlyList<string>? alsoAsWorkflow, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var handle = ReusableActivityImportIdentity.Create(
                "collection",
                accessScope.TenantScope,
                accessScope.UserId,
                Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)));
            var persisted = new ReusableActivityImportCollectionHandle(
                handle,
                accessScope,
                now,
                now.Add(_options.CollectionLifetime),
                contentLength,
                new(handle, definitions, alsoAsWorkflow));
            if (await store.TryCreateCollectionAsync(persisted, cancellationToken))
                return new(handle, persisted.CreatedAt, persisted.ExpiresAt, definitions.Count, persisted.ContentLength);
        }

        throw new ReusableActivityImportPersistenceException(
            "create collection",
            accessScope.TenantScope,
            new InvalidOperationException("Unable to allocate a unique Elsa 3 collection handle."));
    }

    /// <inheritdoc />
    public async ValueTask<ReusableActivityImportAnalysisPage> AnalyzeAsync(
        string collectionHandle,
        int offset,
        int limit,
        ReusableActivityImportAccessScope accessScope,
        CancellationToken cancellationToken = default)
    {
        ValidatePage(offset, limit);
        var collection = await LoadCollectionAsync(collectionHandle, accessScope, cancellationToken);
        var plan = await importer.AnalyzeAsync(collection.Collection, cancellationToken);
        var page = plan.Items.Skip(offset).Take(limit).ToArray();
        var processed = Math.Min(plan.Items.Count, offset + page.Length);
        var diagnosticPage = plan.Diagnostics.Skip(offset).Take(limit).ToArray();
        var processedDiagnostics = Math.Min(plan.Diagnostics.Count, offset + diagnosticPage.Length);
        var totalRows = Math.Max(plan.Items.Count, plan.Diagnostics.Count);
        var nextOffset = offset + limit < totalRows ? offset + limit : (int?)null;
        return new(
            collectionHandle,
            plan.PlanId,
            offset,
            limit,
            processed,
            plan.Items.Count,
            processedDiagnostics,
            plan.Diagnostics.Count,
            nextOffset is null,
            nextOffset,
            page,
            diagnosticPage);
    }

    /// <inheritdoc />
    public async ValueTask<ReusableActivityImportSelectionReadiness> ExpandSelectionAsync(
        string collectionHandle,
        string planId,
        IReadOnlyCollection<string> selectedSourceVersionIds,
        ReusableActivityImportAccessScope accessScope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selectedSourceVersionIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(planId);
        var collection = await LoadCollectionAsync(collectionHandle, accessScope, cancellationToken);
        var plan = await importer.AnalyzeAsync(collection.Collection, cancellationToken);
        EnsurePlan(planId, plan);

        var requested = selectedSourceVersionIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var byId = plan.Items.ToDictionary(x => x.SourceVersionId, StringComparer.Ordinal);
        var diagnostics = plan.AlsoAsWorkflowDiagnostics.ToList();
        foreach (var unknown in requested.Where(x => !byId.ContainsKey(x)))
            diagnostics.Add(SelectionDiagnostic(
                ReusableActivityImportDiagnosticCodes.SelectionInvalid,
                $"Workflow version '{unknown}' is not in the analyzed export.",
                unknown));

        var closure = requested.Where(byId.ContainsKey).ToHashSet(StringComparer.Ordinal);
        var queue = new Queue<string>(closure.Order(StringComparer.Ordinal));
        while (queue.TryDequeue(out var sourceVersionId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var dependency in byId[sourceVersionId].Dependencies.OrderBy(x => x.TargetSourceVersionId, StringComparer.Ordinal))
            {
                if (closure.Add(dependency.TargetSourceVersionId))
                    queue.Enqueue(dependency.TargetSourceVersionId);
            }
        }

        var expanded = closure.Order(StringComparer.Ordinal).ToArray();
        diagnostics.AddRange(expanded.SelectMany(x => byId[x].Diagnostics));
        var orderedDiagnostics = diagnostics
            .DistinctBy(x => DiagnosticIdentity(x), StringComparer.Ordinal)
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ThenBy(x => x.Metadata.GetValueOrDefault("SourceVersionId"), StringComparer.Ordinal)
            .ThenBy(x => x.Path, StringComparer.Ordinal)
            .ToArray();
        return new(
            collectionHandle,
            plan.PlanId,
            requested,
            expanded,
            expanded.Except(requested, StringComparer.Ordinal).ToArray(),
            orderedDiagnostics.All(x => !x.IsError) && requested.Length > 0,
            orderedDiagnostics);
    }

    /// <inheritdoc />
    public ValueTask<ReusableActivityImportReceipt> ApplyAsync(
        string collectionHandle,
        string planId,
        IReadOnlyCollection<string> selectedSourceVersionIds,
        string idempotencyKey,
        ReusableActivityImportAccessScope accessScope,
        CancellationToken cancellationToken = default) =>
        ApplyCoreAsync(collectionHandle, planId, selectedSourceVersionIds, idempotencyKey, accessScope, null, cancellationToken);

    public ValueTask<ReusableActivityImportReceipt> ApplyDraftsAsync(
        string collectionHandle, string planId, IReadOnlyCollection<string> selectedSourceVersionIds, string idempotencyKey,
        ReusableActivityImportAccessScope accessScope, bool publishImportedActivities, CancellationToken cancellationToken) =>
        ApplyCoreAsync(collectionHandle, planId, selectedSourceVersionIds, idempotencyKey, accessScope, publishImportedActivities, cancellationToken);

    private async ValueTask<ReusableActivityImportReceipt> ApplyCoreAsync(
        string collectionHandle, string planId, IReadOnlyCollection<string> selectedSourceVersionIds, string idempotencyKey,
        ReusableActivityImportAccessScope accessScope, bool? publishImportedActivities, CancellationToken cancellationToken)
    {
        ValidateAccessScope(accessScope);
        ValidateIdempotencyKey(idempotencyKey);
        // Checked here, before the upload is loaded: a malformed request is not a refusal of the upload's content.
        ArgumentException.ThrowIfNullOrWhiteSpace(planId);
        ArgumentNullException.ThrowIfNull(selectedSourceVersionIds);
        var selected = selectedSourceVersionIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var selectionFingerprint = SelectionFingerprint(collectionHandle, planId, selected, accessScope, publishImportedActivities);
        if (publishImportedActivities.HasValue && !SupportsDraftImport)
            throw new ReusableActivityDraftImportUnavailableException("The configured importer and store must support current drafts and reserved publication identities.");
        var prior = await store.FindReceiptAsync(idempotencyKey, accessScope, cancellationToken);
        if (prior is not null)
        {
            if (!StringComparer.Ordinal.Equals(prior.CollectionHandle, collectionHandle) ||
                !StringComparer.Ordinal.Equals(prior.PlanId, planId) ||
                !StringComparer.Ordinal.Equals(prior.SelectionFingerprint, selectionFingerprint))
                throw new ReusableActivityImportIdempotencyConflictException(idempotencyKey);
            // The apply this receipt records consumed its upload. Repeating the delete covers an apply that
            // committed and stopped before its delete ran.
            await DiscardCollectionAsync(collectionHandle, accessScope);
            return await WithPublicationsAsync(prior with { Status = ReusableActivityImportReceiptStatus.AlreadyImported }, cancellationToken);
        }

        var collection = await LoadCollectionAsync(collectionHandle, accessScope, cancellationToken);
        ReusableActivityImportApplyResult result;
        try
        {
            result = await importer.ApplyAsync(
                new(planId, collection.Collection, selected, accessScope, idempotencyKey) { PublishImportedActivities = publishImportedActivities },
                cancellationToken);
        }
        catch (Exception exception) when (!LeavesUploadUsable(exception))
        {
            await DiscardCollectionAsync(collectionHandle, accessScope);
            throw;
        }

        var receipt = result.Receipt
                      ?? throw new ReusableActivityImportPersistenceException(
                          "apply",
                          idempotencyKey,
                          new InvalidOperationException("The atomic import adapter did not return a durable receipt."));
        await DiscardCollectionAsync(collectionHandle, accessScope);
        return publishImportedActivities == false ? await WithPublicationsAsync(receipt, cancellationToken) : receipt;
    }

    /// <inheritdoc />
    public async ValueTask<ReusableActivityImportReceipt> GetStatusAsync(
        string idempotencyKey,
        ReusableActivityImportAccessScope accessScope,
        CancellationToken cancellationToken = default)
    {
        ValidateAccessScope(accessScope);
        ValidateIdempotencyKey(idempotencyKey);
        var receipt = await store.FindReceiptAsync(idempotencyKey, accessScope, cancellationToken)
                      ?? throw new ReusableActivityImportNotFoundException("The Elsa 3 import receipt was not found.");
        return await WithPublicationsAsync(receipt, cancellationToken);
    }

    /// <summary>Each imported reusable version's publication state as the publication store holds it now.</summary>
    private async ValueTask<ReusableActivityImportReceipt> WithPublicationsAsync(
        ReusableActivityImportReceipt receipt,
        CancellationToken cancellationToken)
    {
        if (publications is null)
            return receipt;

        var states = new List<ReusableActivityPublicationState>();
        foreach (var source in receipt.Sources.Where(source => source.ActivityDefinitionVersionId is not null))
        {
            var published = await publications.FindAsync(source.ActivityDefinitionVersionId!, cancellationToken) is not null;
            states.Add(new(
                source.ActivityDefinitionVersionId!,
                source.SourceVersionId,
                published ? ReusableActivityPublicationStatus.AlreadyPublished : ReusableActivityPublicationStatus.NotPublished));
        }

        return states.Count == 0 ? receipt : receipt with { Publications = states };
    }

    private async ValueTask<ReusableActivityImportCollectionHandle> LoadCollectionAsync(
        string handle,
        ReusableActivityImportAccessScope accessScope,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(handle);
        ValidateAccessScope(accessScope);
        var collection = await store.FindCollectionAsync(handle, accessScope, cancellationToken)
                         ?? throw new ReusableActivityImportNotFoundException("The Elsa 3 import collection was not found.");
        if (collection.ExpiresAt <= timeProvider.GetUtcNow())
        {
            await DiscardCollectionAsync(handle, accessScope);
            throw new ReusableActivityImportExpiredException(handle);
        }
        return collection;
    }

    /// <summary>
    /// Deletes a decided or expired upload from the ledger. The outcome is already decided when this runs, so the
    /// caller's cancellation does not stop it: a client that disconnects after a refusal must not leave the refused
    /// upload, and whatever literal it holds, in place. For the same reason a failed delete never replaces that
    /// outcome (the receipt, the refusal, the 410). It is logged and the row stays; what deletes it later is set out
    /// under "Upload retention" in the import's <c>EXTENSION_POINTS.md</c>.
    /// </summary>
    private async ValueTask DiscardCollectionAsync(string handle, ReusableActivityImportAccessScope accessScope)
    {
        try
        {
            await store.DeleteCollectionAsync(handle, accessScope, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            logger.LogError(exception, "The decided or expired Elsa 3 import collection upload {Handle} could not be deleted from the import ledger", handle);
        }
    }

    /// <summary>
    /// True for the apply outcomes the caller can continue from with the same upload: a corrected plan or selection,
    /// a resolved identity collision, or a repeat after a persistence failure, a schema write refusal or a
    /// cancellation. A persistence failure includes a commit whose outcome is unknown, where the repeat needs the
    /// collection again. An idempotency conflict inside the commit means a concurrent request won the same key with
    /// other content; when that request applied another upload, this one is still usable under a new key. Every
    /// other outcome refuses the upload's content, such as a mapped literal on an input declared a credential,
    /// and that upload is deleted. Unknown outcomes fall on the deleting side on purpose: deleting an
    /// upload costs its owner a new upload, keeping one may keep a credential at rest.
    /// </summary>
    private static bool LeavesUploadUsable(Exception exception) => exception is
        ReusableActivityDraftImportUnavailableException or
        OperationCanceledException or
        ReusableActivityImportValidationException or
        ReusableActivityImportIdempotencyConflictException or
        ReusableActivityImportCollisionException or
        ReusableActivityImportPersistenceException or
        SchemaWriteRefusedException;

    private void ValidatePage(int offset, int limit)
    {
        if (offset < 0)
            throw new ArgumentOutOfRangeException(nameof(offset));
        if (limit <= 0 || limit > _options.MaximumPageSize)
            throw new ArgumentOutOfRangeException(nameof(limit), $"Page size must be between 1 and {_options.MaximumPageSize}.");
    }

    private static void EnsurePlan(string planId, ReusableActivityImportPlan plan)
    {
        if (!StringComparer.Ordinal.Equals(planId, plan.PlanId))
            throw new ReusableActivityImportValidationException(
                "The analysis that was reviewed is out of date: the export changed since. Analyze it again and review the new analysis.",
                [SelectionDiagnostic(ReusableActivityImportDiagnosticCodes.PlanChanged, "The plan id of the reviewed analysis no longer matches the export.", plan.CollectionId)]);
    }

    private static Elsa3MigrationDiagnostic SelectionDiagnostic(string code, string message, string sourceVersionId) =>
        new(
            Elsa3MigrationDiagnosticSeverity.Error,
            code,
            message,
            guidance: "Analyze the export again and select only workflow versions that its analysis lists, together with every reusable workflow version they use.",
            metadata: new Dictionary<string, string>(StringComparer.Ordinal) { ["SourceVersionId"] = sourceVersionId });

    private static string DiagnosticIdentity(Elsa3MigrationDiagnostic diagnostic) =>
        string.Join('\u001f', diagnostic.Code, diagnostic.Path, diagnostic.Metadata.GetValueOrDefault("SourceVersionId"), diagnostic.Metadata.GetValueOrDefault("cyclePath"));

    public static string SelectionFingerprint(
        string collectionHandle,
        string planId,
        IReadOnlyCollection<string> selectedSourceVersionIds,
        ReusableActivityImportAccessScope accessScope) =>
        SelectionFingerprint(collectionHandle, planId, selectedSourceVersionIds, accessScope, null);

    public static string SelectionFingerprint(
        string collectionHandle, string planId, IReadOnlyCollection<string> selectedSourceVersionIds,
        ReusableActivityImportAccessScope accessScope, bool? publishImportedActivities) =>
        ReusableActivityImportIdentity.Create(
            publishImportedActivities switch { true => "selection-publish-activities", false => "selection-drafts", null => "selection" },
            collectionHandle,
            planId,
            accessScope.TenantScope,
            accessScope.UserId,
            string.Join('\u001f', selectedSourceVersionIds.Order(StringComparer.Ordinal)));

    private static void ValidateAccessScope(ReusableActivityImportAccessScope accessScope)
    {
        ArgumentNullException.ThrowIfNull(accessScope);
        ArgumentException.ThrowIfNullOrWhiteSpace(accessScope.UserId);
    }

    private static void ValidateIdempotencyKey(string idempotencyKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        if (idempotencyKey.Length > 200)
            throw new ArgumentOutOfRangeException(nameof(idempotencyKey), "Idempotency keys cannot exceed 200 characters.");
    }

    internal static ReusableActivityImportOptions ValidateOptions(ReusableActivityImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaximumUploadBytes <= 0 ||
            options.MaximumExpandedBytes <= 0 ||
            options.MaximumArchiveEntries <= 0 ||
            options.MaximumSourceVersions <= 0 ||
            options.DefaultPageSize <= 0 ||
            options.MaximumPageSize < options.DefaultPageSize ||
            options.CollectionLifetime <= TimeSpan.Zero ||
            options.ExpiredCollectionSweepInterval <= TimeSpan.Zero ||
            options.ExpiredCollectionSweepBatchSize <= 0)
            throw new InvalidOperationException("Elsa 3 import bounds must all be positive and the maximum page size must cover the default.");
        return options;
    }
}
