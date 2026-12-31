using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using Elsa.Decisions.Core;
using Elsa.Decisions.Persistence.Core;

namespace Elsa.Decisions.Design;

/// <summary>Applies resource-specific disclosure and lifecycle rules after the entry policy has granted access.</summary>
internal sealed class DecisionDesignService(
    IDecisionReader reader,
    IDecisionWriter writer,
    IDecisionCompiler compiler,
    IDecisionEvaluator evaluator,
    IDecisionAccessPolicy policy,
    DecisionDesignOptions options,
    TimeProvider? timeProvider = null) : IDecisionOperations
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private static readonly JsonSerializerOptions Json = new(Elsa.Serialization.Core.JsonBaseline.Options);
    private static readonly HashSet<string> Statuses = ["Success", "NoMatch", "InvalidInput", "Unsupported", "HitPolicyViolation", "Unavailable"];

    public async Task<IReadOnlyList<DecisionAssetView>> ListAsync(DecisionCaller caller, CancellationToken cancellationToken = default)
    {
        var result = new List<DecisionAssetView>();
        foreach (var asset in await reader.ListAssetsAsync(caller.TenantId, cancellationToken))
            if (asset.DeletedAt is null)
                result.Add(await AssetViewAsync(caller, asset, cancellationToken));
        return result;
    }

    public async Task<IReadOnlyList<DecisionAssetView>> RecycleBinAsync(DecisionCaller caller, CancellationToken cancellationToken = default)
    {
        var result = new List<DecisionAssetView>();
        foreach (var asset in await reader.ListAssetsAsync(caller.TenantId, cancellationToken))
            if (asset.DeletedAt is not null)
                result.Add(await AssetViewAsync(caller, asset, cancellationToken));
        return result.OrderByDescending(asset => asset.DeletedAt).ToArray();
    }

    public async Task<DecisionAssetView> GetAsync(DecisionCaller caller, string id, CancellationToken cancellationToken = default)
    {
        var asset = await RequireAssetAsync(caller, id, cancellationToken);
        return await AssetViewAsync(caller, asset, cancellationToken);
    }

    public async Task<DecisionAssetView> SaveAsync(DecisionCaller caller, string? id, SaveDecisionRequest request, CancellationToken cancellationToken = default)
    {
        if (id is not null)
        {
            var existing = await RequireAssetAsync(caller, id, cancellationToken);
            await RequirePermissionAsync(caller, DecisionPermissions.Source, existing, cancellationToken);
            if (existing.IsSensitive)
                await RequirePermissionAsync(caller, DecisionPermissions.SensitiveValues, existing, cancellationToken);
        }
        if (request.IsSensitive)
            await RequirePermissionAsync(caller, DecisionPermissions.SensitiveValues, id, cancellationToken);
        ValidateXml(request.Xml, cancellationToken);
        var saved = await writer.SaveAssetAsync(Operation(caller, request.OperationId), new(id, request.ExpectedRevision,
            request.Name, request.Description, request.Xml, Hash(request.Xml), request.IsSensitive), cancellationToken);
        return await AssetViewAsync(caller, await RequireAssetAsync(caller, saved.Id, cancellationToken), cancellationToken);
    }

    public async Task<DecisionValidation> ValidateAsync(DecisionCaller caller, string id, ValidateDecisionRequest request, CancellationToken cancellationToken = default)
    {
        var asset = await RequireAssetAsync(caller, id, cancellationToken);
        RequireRevision(asset.Revision, request.ExpectedRevision);
        if (asset.IsSensitive)
            await RequirePermissionAsync(caller, DecisionPermissions.SensitiveValues, asset, cancellationToken);
        var result = compiler.Compile(asset.Xml, cancellationToken);
        return new(result.Success, result.Diagnostics, asset.SourceHash);
    }

    public async Task<DecisionVersionView> PublishAsync(DecisionCaller caller, string id, PublishDecisionRequest request, CancellationToken cancellationToken = default)
    {
        var operation = Operation(caller, request.OperationId);
        // Match the store's explicit object command slot, including its CLR-versus-carried-JSON discriminator.
        var fingerprint = Fingerprint(new { kind = "publish", command = (object)new { AssetId = id, request.ExpectedRevision } });
        if (await reader.FindOperationAsync(operation, cancellationToken) is { } prior)
        {
            if (prior.Kind != "publish" || prior.Fingerprint != fingerprint)
                throw Conflict();
            return await VersionViewAsync(caller, await RequireVersionAsync(caller, id, prior.Confirmation.Id, cancellationToken), cancellationToken);
        }
        var asset = await RequireAssetAsync(caller, id, cancellationToken);
        if (asset.IsSensitive)
            await RequirePermissionAsync(caller, DecisionPermissions.SensitiveValues, asset, cancellationToken);
        var compiled = compiler.Compile(asset.Xml, cancellationToken);
        if (!compiled.Success || compiled.Artifact is null)
            throw new DecisionDesignException("unsupported", "The decision cannot be published under the supported profile.");
        var saved = await writer.PublishAsync(Operation(caller, request.OperationId), new(id, request.ExpectedRevision, compiled.Artifact), cancellationToken);
        return await VersionViewAsync(caller, await RequireVersionAsync(caller, id, saved.Id, cancellationToken), cancellationToken);
    }

    public async Task<DecisionWriteConfirmation> UnpublishAsync(DecisionCaller caller, string id, DecisionLifecycleRequest request, CancellationToken cancellationToken = default)
    {
        var operation = Operation(caller, request.OperationId);
        var command = new DecisionAssetLifecycle(id, request.ExpectedRevision);
        if (await FindReplayAsync(operation, "asset.unpublish", command, cancellationToken) is { } replay)
            return replay;
        var asset = await RequireAssetAsync(caller, id, cancellationToken);
        RequireRevision(asset.Revision, request.ExpectedRevision);
        if (asset.PublishedVersionId is null)
            throw Conflict();
        return await writer.UnpublishAsync(operation, command, cancellationToken);
    }

    public async Task<DecisionWriteConfirmation> RecycleAsync(DecisionCaller caller, string id, DecisionLifecycleRequest request, CancellationToken cancellationToken = default)
    {
        var operation = Operation(caller, request.OperationId);
        var command = new DecisionAssetLifecycle(id, request.ExpectedRevision);
        if (await FindReplayAsync(operation, "asset.recycle", command, cancellationToken) is { } replay)
            return replay;
        var asset = await RequireAssetAsync(caller, id, cancellationToken);
        RequireRevision(asset.Revision, request.ExpectedRevision);
        return await writer.RecycleAsync(operation, command, cancellationToken);
    }

    public async Task<DecisionWriteConfirmation> RestoreAsync(DecisionCaller caller, string id, DecisionLifecycleRequest request, CancellationToken cancellationToken = default)
    {
        var operation = Operation(caller, request.OperationId);
        var command = new DecisionAssetLifecycle(id, request.ExpectedRevision);
        if (await FindReplayAsync(operation, "asset.restore", command, cancellationToken) is { } replay)
            return replay;
        var asset = await RequireDeletedAssetAsync(caller, id, cancellationToken);
        RequireRevision(asset.Revision, request.ExpectedRevision);
        return await writer.RestoreAsync(operation, command, cancellationToken);
    }

    public async Task<DecisionWriteConfirmation> PurgeAsync(DecisionCaller caller, string id, DecisionLifecycleRequest request, CancellationToken cancellationToken = default)
    {
        var operation = Operation(caller, request.OperationId);
        var command = new DecisionAssetLifecycle(id, request.ExpectedRevision);
        if (await FindReplayAsync(operation, "asset.purge", command, cancellationToken) is { } replay)
            return replay;
        var asset = await RequireDeletedAssetAsync(caller, id, cancellationToken);
        RequireRevision(asset.Revision, request.ExpectedRevision);
        return await writer.PurgeAsync(operation, command, cancellationToken);
    }

    public async Task<IReadOnlyList<DecisionVersionView>> VersionsAsync(DecisionCaller caller, string id, CancellationToken cancellationToken = default)
    {
        _ = await RequireAssetAsync(caller, id, cancellationToken);
        var result = new List<DecisionVersionView>();
        foreach (var version in await reader.ListVersionsAsync(caller.TenantId, id, cancellationToken))
            result.Add(await VersionViewAsync(caller, version, cancellationToken));
        return result.OrderByDescending(v => v.Number).ToArray();
    }

    public async Task<DecisionVersionView> GetVersionAsync(DecisionCaller caller, DecisionVersionReference version, CancellationToken cancellationToken = default)
    {
        var (id, versionId) = version;
        _ = await RequireAssetAsync(caller, id, cancellationToken);
        return await VersionViewAsync(caller, await RequireVersionAsync(caller, id, versionId, cancellationToken), cancellationToken);
    }

    public async Task<DecisionAssetView> CloneAsync(DecisionCaller caller, string id, CloneDecisionRequest request, CancellationToken cancellationToken = default)
    {
        var asset = await RequireAssetAsync(caller, id, cancellationToken);
        var version = await RequireVersionAsync(caller, id, request.VersionId, cancellationToken);
        if (asset.IsSensitive || version.IsSensitive)
            await RequirePermissionAsync(caller, DecisionPermissions.SensitiveValues, version, cancellationToken);
        // Source reads can outlive a grant. Recheck the nested save before changing the draft.
        await RequirePermissionAsync(caller, DecisionPermissions.Manage, id, cancellationToken);
        return await SaveAsync(caller, id, new(request.OperationId, asset.Name, version.Xml, asset.Description, request.ExpectedRevision,
            asset.IsSensitive || version.IsSensitive), cancellationToken);
    }

    public async Task<DecisionEvaluation> EvaluateAsync(DecisionCaller caller, string id, EvaluateDecisionRequest request, CancellationToken cancellationToken = default)
    {
        var asset = await RequireAssetAsync(caller, id, cancellationToken);
        if (asset.PublishedVersionId is null)
            throw Conflict();
        var version = await RequireVersionAsync(caller, id, request.VersionId, cancellationToken);
        if (version.IsSensitive)
            await RequirePermissionAsync(caller, DecisionPermissions.SensitiveValues, version, cancellationToken);
        if (request.Inputs is null || request.Inputs.Count > 32 || Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(request.Inputs, Json)) > 256 * 1024)
            throw new DecisionDesignException("invalid", "Decision inputs exceed their supported bound.");
        return evaluator.Evaluate(version.Artifact, new Dictionary<string, DecisionValue>(request.Inputs, StringComparer.Ordinal), request.Budget, cancellationToken);
    }

    public async Task<string> ExportAsync(DecisionCaller caller, string id, string? versionId, CancellationToken cancellationToken = default)
    {
        _ = await RequireAssetAsync(caller, id, cancellationToken);
        if (versionId is not null)
        {
            var version = await RequireVersionAsync(caller, id, versionId, cancellationToken);
            if (version.IsSensitive)
                await RequirePermissionAsync(caller, DecisionPermissions.SensitiveValues, version, cancellationToken);
            return version.Xml;
        }
        var asset = await RequireAssetAsync(caller, id, cancellationToken);
        if (asset.IsSensitive)
            await RequirePermissionAsync(caller, DecisionPermissions.SensitiveValues, asset, cancellationToken);
        return asset.Xml;
    }

    public async Task<IReadOnlyList<DecisionCaseView>> CasesAsync(DecisionCaller caller, string id, CancellationToken cancellationToken = default)
    {
        _ = await RequireAssetAsync(caller, id, cancellationToken);
        var result = new List<DecisionCaseView>();
        foreach (var item in await reader.ListCasesAsync(caller.TenantId, id, cancellationToken))
            result.Add(await CaseViewAsync(caller, item, cancellationToken));
        return result;
    }

    public async Task<DecisionCaseView> SaveCaseAsync(DecisionCaller caller, string id, string? caseId, SaveDecisionCaseRequest request, CancellationToken cancellationToken = default)
    {
        var asset = await RequireAssetAsync(caller, id, cancellationToken);
        var existing = caseId is null ? null : await reader.FindCaseAsync(caller.TenantId, id, caseId, cancellationToken) ?? throw Missing();
        if (asset.IsSensitive || existing?.IsSensitive == true || request.IsSensitive)
            await RequirePermissionAsync(caller, DecisionPermissions.SensitiveValues, id, cancellationToken);
        if (!Statuses.Contains(request.ExpectedStatus))
            throw new DecisionDesignException("invalid", "The expected decision status is unsupported.");
        // Error outcomes carry a raw null result; successful and NoMatch outcomes use exact tagged values.
        if (request.ExpectedResult.ValueKind != JsonValueKind.Null || request.ExpectedStatus is "Success" or "NoMatch")
            ValidateExpected(request.ExpectedResult);
        var saved = await writer.SaveCaseAsync(Operation(caller, request.OperationId), new(id, caseId, request.ExpectedRevision, request.Name,
            request.Inputs, request.ExpectedStatus, request.ExpectedResult, asset.IsSensitive || request.IsSensitive), cancellationToken);
        return await CaseViewAsync(caller, await reader.FindCaseAsync(caller.TenantId, id, saved.Id, cancellationToken) ?? throw Missing(), cancellationToken);
    }

    public async Task DeleteCaseAsync(DecisionCaller caller, string id, string caseId, string operationId, string expectedRevision, CancellationToken cancellationToken = default)
    {
        _ = await writer.DeleteCaseAsync(Operation(caller, operationId), id, caseId, expectedRevision, cancellationToken);
    }

    public async Task<DecisionTestReceipt> TestAsync(DecisionCaller caller, string id, TestDecisionRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Cases is null || request.Cases.Count is < 1 or > 1000 || request.Cases.Any(item => item is null)
            || request.Cases.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != request.Cases.Count
            || (request.VersionId is null) == (request.CandidateRevision is null))
            throw new DecisionDesignException("invalid", "Choose one exact candidate and a bounded set of distinct cases.");

        var fingerprint = Fingerprint(new { assetId = id, request.CandidateHash, request.CandidateRevision, request.VersionId, request.Cases });
        var operation = Operation(caller, request.OperationId);
        if (await reader.FindCompletedOperationAsync(operation, id, cancellationToken) is { } prior)
        {
            if (prior.RequestFingerprint != fingerprint)
                throw Conflict();
            return await ReceiptViewAsync(caller, prior, cancellationToken);
        }

        var evaluatedAt = _timeProvider.GetUtcNow();
        DecisionArtifact? artifact = null;
        DecisionAsset? draft = null;
        bool sensitive;
        string candidateId;
        if (request.VersionId is { } versionId)
        {
            var version = await RequireVersionAsync(caller, id, versionId, cancellationToken);
            RequireRevision(version.SourceHash, request.CandidateHash);
            artifact = version.Artifact;
            sensitive = version.IsSensitive;
            candidateId = version.Id;
        }
        else
        {
            draft = await RequireAssetAsync(caller, id, cancellationToken);
            RequireRevision(draft.Revision, request.CandidateRevision!);
            RequireRevision(draft.SourceHash, request.CandidateHash);
            sensitive = draft.IsSensitive;
            candidateId = draft.Revision;
        }

        var frozenCases = new List<DecisionCase>();
        foreach (var selected in request.Cases)
        {
            var item = await reader.FindCaseAsync(caller.TenantId, id, selected.Id, cancellationToken) ?? throw Conflict();
            RequireRevision(item.Revision, selected.Revision);
            frozenCases.Add(item);
            sensitive |= item.IsSensitive;
        }

        if (sensitive)
            await RequirePermissionAsync(caller, DecisionPermissions.SensitiveValues, id, cancellationToken);

        if (draft is not null)
        {
            var compilation = compiler.Compile(draft.Xml, cancellationToken);
            if (!compilation.Success || compilation.Artifact is null)
                throw new DecisionDesignException("unsupported", "The exact candidate cannot be evaluated.", diagnostics: compilation.Diagnostics);
            artifact = compilation.Artifact;
        }

        var identities = new List<DecisionCaseIdentity>();
        var comparisons = new List<DecisionCaseComparison>();
        var remainingOperations = 1_000_000;
        foreach (var item in frozenCases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            identities.Add(new(item.Id, item.Revision, Fingerprint(item)));
            if (remainingOperations <= 0)
                throw new DecisionDesignException("budget", "The complete test exceeds its operation budget; no completed receipt was recorded.");
            var result = evaluator.Evaluate(artifact!, item.Inputs, remainingOperations, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.Status == "Cancelled")
                throw new DecisionDesignException("cancelled", "Decision evaluation was cancelled. No completed receipt was recorded.");
            remainingOperations -= result.Operations;
            if (result.Status == "BudgetExceeded")
                throw new DecisionDesignException("budget", "The complete test exceeds its operation budget; no completed receipt was recorded.");
            var path = item.ExpectedStatus == result.Status ? Difference(item.ExpectedResult, result.Result, "$") : "$.status";
            comparisons.Add(new(item.Id, item.Name, path is null, result.Status, path, item.ExpectedResult.Clone(), result.Result.Clone(),
                result.Trace.Where(x => x.Matched).Select(x => x.RuleId).ToArray(),
                result.Trace.Where(x => x.Selected).Select(x => x.RuleId).ToArray(), result.Trace));
        }

        var runId = "run-" + Elsa.Serialization.Core.JsonHashInput.Hash(new[] { caller.TenantId, caller.SubjectId, request.OperationId });
        var transient = new DecisionTestReceipt(runId, id, caller.SubjectId, fingerprint, candidateId, request.CandidateHash, identities,
            comparisons, comparisons.All(x => x.Passed), true, sensitive, evaluatedAt, _timeProvider.GetUtcNow())
        {
            CaseInputs = frozenCases.ToDictionary(item => item.Id,
                item => (IReadOnlyDictionary<string, DecisionValue>)new Dictionary<string, DecisionValue>(item.Inputs, StringComparer.Ordinal),
                StringComparer.Ordinal)
        };
        var retainDetails = options.RetainDetailedTestHistory && await IsAllowedAsync(caller, DecisionPermissions.SensitiveValues, id, cancellationToken);
        var retained = retainDetails ? transient : transient with
        {
            HasDetailedPayload = false,
            CaseInputs = null,
            Comparisons = comparisons.Select(Summary).ToArray()
        };
        var confirmation = await writer.SaveCompletedRunAsync(operation, retained, cancellationToken);
        if (confirmation.Replayed)
            return await ReceiptViewAsync(caller, await reader.FindRunAsync(caller.TenantId, id, confirmation.Id, cancellationToken) ?? throw Missing(), cancellationToken);
        return transient;
    }

    public async Task<IReadOnlyList<DecisionTestReceipt>> RunsAsync(DecisionCaller caller, string id, CancellationToken cancellationToken = default)
    {
        _ = await RequireAssetAsync(caller, id, cancellationToken);
        var result = new List<DecisionTestReceipt>();
        foreach (var run in await reader.ListRunsAsync(caller.TenantId, id, cancellationToken))
            result.Add(await ReceiptViewAsync(caller, run, cancellationToken));
        return result.OrderByDescending(x => x.CompletedAt).ToArray();
    }

    public async Task<DecisionTestReceipt> GetRunAsync(DecisionCaller caller, DecisionTestRunReference run, CancellationToken cancellationToken = default)
    {
        var (id, runId) = run;
        _ = await RequireAssetAsync(caller, id, cancellationToken);
        return await ReceiptViewAsync(caller, await reader.FindRunAsync(caller.TenantId, id, runId, cancellationToken) ?? throw Missing(), cancellationToken);
    }

    public async Task DeleteRunAsync(DecisionCaller caller, DecisionTestRunReference run, string operationId, CancellationToken cancellationToken = default)
    {
        var (id, runId) = run;
        _ = await RequireAssetAsync(caller, id, cancellationToken);
        _ = await writer.DeleteRunAsync(Operation(caller, operationId), id, runId, cancellationToken);
    }

    private async Task<bool> CanReadSourceAsync(DecisionCaller caller, object resource, bool isSensitive, CancellationToken cancellationToken) =>
        await IsAllowedAsync(caller, DecisionPermissions.Source, resource, cancellationToken)
        && (!isSensitive || await IsAllowedAsync(caller, DecisionPermissions.SensitiveValues, resource, cancellationToken));

    private async Task<DecisionAssetView> AssetViewAsync(DecisionCaller caller, DecisionAsset asset, CancellationToken cancellationToken)
    {
        var source = await CanReadSourceAsync(caller, asset, asset.IsSensitive, cancellationToken);
        return new(asset.Id, asset.Name, asset.Description, asset.Revision, asset.SourceHash, source ? asset.Xml : null,
            asset.IsSensitive, asset.PublishedVersionId, asset.CreatedAt, asset.UpdatedAt, asset.DeletedAt);
    }

    private async Task<DecisionVersionView> VersionViewAsync(DecisionCaller caller, DecisionVersion version, CancellationToken cancellationToken)
    {
        var source = await CanReadSourceAsync(caller, version, version.IsSensitive, cancellationToken);
        return new(version.Id, version.AssetId, version.Number, version.Name, version.SourceHash, version.Artifact.ContentHash,
            version.Artifact.ProfileId, version.Artifact.SemanticsId, source ? version.Xml : null, version.IsSensitive, version.PublishedAt);
    }

    private async Task<DecisionCaseView> CaseViewAsync(DecisionCaller caller, DecisionCase item, CancellationToken cancellationToken)
    {
        var visible = !item.IsSensitive || await IsAllowedAsync(caller, DecisionPermissions.SensitiveValues, item, cancellationToken);
        return new(item.Id, item.AssetId, item.Name, item.Revision, visible ? item.Inputs : null, item.ExpectedStatus,
            visible ? item.ExpectedResult : null, item.IsSensitive, item.CreatedAt, item.UpdatedAt);
    }

    private async Task<DecisionTestReceipt> ReceiptViewAsync(DecisionCaller caller, DecisionTestReceipt run, CancellationToken cancellationToken)
    {
        var sensitiveAccess = await IsAllowedAsync(caller, DecisionPermissions.SensitiveValues, run, cancellationToken);
        if (sensitiveAccess)
            return run;
        return run with
        {
            HasDetailedPayload = false, CaseInputs = null,
            Comparisons = run.Comparisons.Select(x => run.IsSensitive
                ? Summary(x) with { MatchedRules = [], SelectedRules = [], Trace = [] } : Summary(x)).ToArray()
        };
    }

    private static DecisionCaseComparison Summary(DecisionCaseComparison value) => value with { Expected = null, Actual = null };

    private async Task<DecisionAsset> RequireAssetAsync(DecisionCaller caller, string id, CancellationToken cancellationToken)
    {
        var asset = await reader.FindAssetAsync(caller.TenantId, id, cancellationToken);
        return asset is null || asset.DeletedAt is not null ? throw Missing() : asset;
    }

    private async Task<DecisionAsset> RequireDeletedAssetAsync(DecisionCaller caller, string id, CancellationToken cancellationToken)
    {
        var asset = await reader.FindAssetAsync(caller.TenantId, id, cancellationToken);
        if (asset is null)
            throw Missing();
        if (asset.DeletedAt is null)
            throw Conflict();
        return asset;
    }

    private async Task<DecisionWriteConfirmation?> FindReplayAsync(DecisionOperation operation, string kind, DecisionAssetLifecycle command, CancellationToken cancellationToken)
    {
        var prior = await reader.FindOperationAsync(operation, cancellationToken);
        if (prior is null)
            return null;
        // Match the store's explicit object command slot, including its CLR-versus-carried-JSON discriminator.
        if (prior.Kind != kind || prior.Fingerprint != Fingerprint(new { kind, command = (object)command }))
            throw Conflict();
        return prior.Confirmation with { Replayed = true };
    }

    private async Task<DecisionVersion> RequireVersionAsync(DecisionCaller caller, string id, string versionId, CancellationToken cancellationToken) =>
        await reader.FindVersionAsync(caller.TenantId, id, versionId, cancellationToken) ?? throw Missing();

    private ValueTask<bool> IsAllowedAsync(DecisionCaller caller, string permission, object? resource, CancellationToken cancellationToken) =>
        policy.IsAllowedAsync(caller, permission, resource, cancellationToken);

    private async Task RequirePermissionAsync(DecisionCaller caller, string permission, object? resource, CancellationToken cancellationToken)
    {
        if (!await IsAllowedAsync(caller, permission, resource, cancellationToken))
            throw new DecisionDesignException("forbidden", "The requested decision operation is not permitted.");
    }

    private static DecisionOperation Operation(DecisionCaller caller, string operationId) => new(caller.TenantId, caller.SubjectId, operationId);

    private static void RequireRevision(string actual, string expected)
    {
        if (actual != expected)
            throw Conflict();
    }

    private static DecisionDesignException Conflict() => new("conflict", "The exact decision candidate, case revision or operation content is unavailable.");
    private static DecisionDesignException Missing() => new("not-found", "The decision resource is unavailable.");
    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static void ValidateXml(string xml, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(xml) || Encoding.UTF8.GetByteCount(xml) > 1024 * 1024)
            throw new DecisionDesignException("invalid", "The decision source exceeds its supported bound.");
        try
        {
            var parserXml = xml.Length > 0 && xml[0] == '\uFEFF' ? xml[1..] : xml;
            using var reader = XmlReader.Create(new StringReader(parserXml), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024 });
            var count = 0;
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.Depth > 64 || ++count > 100000)
                    throw new DecisionDesignException("invalid", "The decision source exceeds its supported structural bound.");
            }
        }
        catch (XmlException exception)
        {
            throw new DecisionDesignException("invalid", "The decision source is not supported well-formed XML.", exception);
        }
    }

    private static string Fingerprint(object value)
    {
        return Elsa.Serialization.Core.JsonHashInput.Hash(Elsa.Serialization.Core.JsonHashInput.ProjectOpaqueClr(value, _ => null));
    }

    private static string? Difference(JsonElement expected, JsonElement actual, string path)
    {
        if (expected.ValueKind != actual.ValueKind)
            return path;
        if (expected.ValueKind == JsonValueKind.Object)
        {
            if (expected.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String && kind.GetString() == "number" && expected.TryGetProperty("value", out var number) &&
                actual.TryGetProperty("kind", out var actualKind) && actualKind.ValueKind == JsonValueKind.String && actualKind.GetString() == "number" && actual.TryGetProperty("value", out var actualNumber))
                return NormalizeNumber(number.GetString()!) == NormalizeNumber(actualNumber.GetString()!) ? null : path;
            var left = expected.EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();
            var right = actual.EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();
            if (!left.Select(x => x.Name).SequenceEqual(right.Select(x => x.Name)))
                return path;
            for (var index = 0; index < left.Length; index++)
            {
                var difference = Difference(left[index].Value, right[index].Value, path + "." + left[index].Name);
                if (difference is not null)
                    return difference;
            }
            return null;
        }
        if (expected.ValueKind == JsonValueKind.Array)
        {
            if (expected.GetArrayLength() != actual.GetArrayLength())
                return path;
            for (var index = 0; index < expected.GetArrayLength(); index++)
            {
                var difference = Difference(expected[index], actual[index], path + "[" + index + "]");
                if (difference is not null)
                    return difference;
            }
            return null;
        }
        return Elsa.Serialization.Core.JsonCanonicalForm.Equals(expected, actual) ? null : path;
    }

    private static void ValidateExpected(JsonElement value, int depth = 0)
    {
        if (depth > 32)
            throw new DecisionDesignException("invalid", "The expected result exceeds its supported depth.");
        if (value.ValueKind == JsonValueKind.Array)
        {
            if (value.GetArrayLength() > 1000)
                throw new DecisionDesignException("invalid", "The expected result exceeds its supported size.");
            foreach (var item in value.EnumerateArray()) ValidateExpected(item, depth + 1);
            return;
        }
        if (value.ValueKind != JsonValueKind.Object)
            throw new DecisionDesignException("invalid", "Expected results use exact tagged decision values.");
        if (value.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String &&
            (kind.GetString() is "null" or "boolean" or "string" or "number") &&
            value.TryGetProperty("value", out var scalar) && value.EnumerateObject().Count() == 2)
        {
            var name = kind.GetString();
            var valid = name switch
            {
                "null" => scalar.ValueKind == JsonValueKind.Null,
                "boolean" => scalar.ValueKind == JsonValueKind.String && scalar.GetString() is "true" or "false",
                "string" => scalar.ValueKind == JsonValueKind.String && scalar.GetString()!.Length <= 4096,
                "number" => scalar.ValueKind == JsonValueKind.String && scalar.GetString()!.Length <= 256 &&
                    System.Text.RegularExpressions.Regex.IsMatch(scalar.GetString()!, @"^[+-]?[0-9]+(?:\.[0-9]+)?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant),
                _ => false
            };
            if (!valid)
                throw new DecisionDesignException("invalid", "An expected scalar is malformed or unsupported.");
            return;
        }
        if (value.EnumerateObject().Count() > 16)
            throw new DecisionDesignException("invalid", "The expected row has too many outputs.");
        foreach (var property in value.EnumerateObject())
            ValidateExpected(property.Value, depth + 1);
    }

    private static string NormalizeNumber(string value)
    {
        var negative = value.StartsWith('-');
        var body = value.TrimStart('+', '-');
        var pieces = body.Split('.');
        var whole = pieces[0].TrimStart('0');
        if (whole.Length == 0)
            whole = "0";
        var fraction = pieces.Length == 2 ? pieces[1].TrimEnd('0') : "";
        return (negative && (whole != "0" || fraction.Length > 0) ? "-" : "") + whole + (fraction.Length > 0 ? "." + fraction : "");
    }
}
