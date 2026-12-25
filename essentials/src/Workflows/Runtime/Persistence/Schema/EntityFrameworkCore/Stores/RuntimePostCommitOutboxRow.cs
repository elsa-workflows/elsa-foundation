using System.Text.Json;
using Elsa.Persistence.EntityFramework;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

/// <summary>The checked projection shared by Runtime outbox writes and reads.</summary>
internal static class RuntimePostCommitOutboxRow
{
    internal static RuntimePostCommitOutboxEntity ToEntity(
        RuntimePostCommitOutboxItem item,
        string scope,
        string id,
        long revision,
        string writeVersion)
    {
        if (item.StandaloneIngress.Scope.Value != scope)
            throw new InvalidOperationException("The declared recipient source does not belong to this provider write scope.");
        return new()
        {
            Id = id,
            ScopeKey = EfRuntimeOperationalStoreSupport.Encode(scope),
            ScopeKeyHash = EfRuntimeOperationalStoreSupport.Hash(scope),
            OutboxItemId = EfRuntimeOperationalStoreSupport.Encode(item.OutboxItemId),
            OutboxItemIdHash = EfRuntimeOperationalStoreSupport.Hash(item.OutboxItemId),
            OutboxItemIdOrderKey = OutboxOrderKey(item.OutboxItemId),
            // Nothing reads these two; they only fill required columns until the table loses them.
            IntentKind = string.Empty,
            IntentKindHash = string.Empty,
            Status = (int)item.Status,
            RecordedAtUtcTicks = item.RecordedAt.UtcTicks,
            ClaimableAtUtcTicks = ClaimableAtTicks(item),
            ClaimableIsEligible = item.ClaimableAt is not null,
            ContentJson = RuntimeArtifactJson.Serialize(item),
            SchemaVersion = writeVersion,
            Revision = revision
        };
    }

    internal static void Copy(
        RuntimePostCommitOutboxEntity row,
        RuntimePostCommitOutboxItem item,
        string scope,
        long revision,
        string writeVersion)
    {
        var replacement = ToEntity(item, scope, row.Id, revision, writeVersion);
        row.ScopeKey = replacement.ScopeKey;
        row.ScopeKeyHash = replacement.ScopeKeyHash;
        row.OutboxItemId = replacement.OutboxItemId;
        row.OutboxItemIdHash = replacement.OutboxItemIdHash;
        row.OutboxItemIdOrderKey = replacement.OutboxItemIdOrderKey;
        row.Status = replacement.Status;
        row.RecordedAtUtcTicks = replacement.RecordedAtUtcTicks;
        row.ClaimableAtUtcTicks = replacement.ClaimableAtUtcTicks;
        row.ClaimableIsEligible = replacement.ClaimableIsEligible;
        row.ContentJson = replacement.ContentJson;
        row.SchemaVersion = replacement.SchemaVersion;
        row.Revision = revision;
    }

    internal static RuntimePostCommitOutboxItem ReadChecked(
        RuntimePostCommitOutboxEntity row,
        string scope,
        string? expectedOutboxItemId = null)
    {
        if (EfSchemaVersion.NotReadable(RuntimePostCommitOutboxEfModule.Chain, row.SchemaVersion) ||
            row.Revision <= 0 ||
            row.ScopeKey != EfRuntimeOperationalStoreSupport.Encode(scope) ||
            row.ScopeKeyHash != EfRuntimeOperationalStoreSupport.Hash(scope))
        {
            throw new InvalidDataException("The post-commit outbox row scope, schema, or revision projection is corrupt.");
        }

        string outboxItemId;
        try
        {
            outboxItemId = EfRuntimeOperationalStoreSupport.Decode(row.OutboxItemId);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            throw new InvalidDataException("The post-commit outbox logical identity projection is invalid.", exception);
        }

        if (expectedOutboxItemId is not null && !StringComparer.Ordinal.Equals(outboxItemId, expectedOutboxItemId))
        {
            throw new InvalidOperationException(
                $"Post-commit outbox physical identity collision detected for '{expectedOutboxItemId}'.");
        }

        if (row.Id != RowId(scope, outboxItemId) ||
            row.OutboxItemIdHash != EfRuntimeOperationalStoreSupport.Hash(outboxItemId) ||
            row.OutboxItemIdOrderKey != OutboxOrderKey(outboxItemId))
        {
            throw new InvalidDataException("The post-commit outbox logical identity projection is corrupt.");
        }

        RuntimePostCommitOutboxItem item;
        try
        {
            item = RuntimeArtifactJson.Deserialize<RuntimePostCommitOutboxItem>(row.ContentJson);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            throw new InvalidDataException("The persisted post-commit outbox item is not valid current data.", exception);
        }

        if (item.StandaloneIngress.Scope.Value != scope)
            throw new InvalidDataException("The recipient protocol scope differs from its physical source row.");

        if (!StringComparer.Ordinal.Equals(item.OutboxItemId, outboxItemId) ||
            row.Status != (int)item.Status ||
            row.RecordedAtUtcTicks != item.RecordedAt.UtcTicks ||
            row.ClaimableAtUtcTicks != ClaimableAtTicks(item) ||
            row.ClaimableIsEligible != item.ClaimableAt is not null)
        {
            throw new InvalidDataException("The post-commit outbox identity or delivery projection does not match its content.");
        }

        return item;
    }

    private static long ClaimableAtTicks(RuntimePostCommitOutboxItem item) => (item.ClaimableAt ?? DateTimeOffset.MaxValue).UtcTicks;

    internal static string RowId(string scope, string outboxItemId) =>
        EfRuntimeOperationalStoreSupport.CompositeId(
            scope,
            RuntimePostCommitOutboxIdentity.CreateProjectionValue(outboxItemId));

    internal static string OutboxOrderKey(string value)
        => EfRelationalIdentity.CreateOrdinalTextOrderKey(value);
}
