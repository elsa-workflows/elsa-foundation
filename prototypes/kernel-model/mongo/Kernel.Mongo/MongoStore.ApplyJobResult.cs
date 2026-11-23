using Contract = Kernel.Foundation.Contracts;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Kernel.Mongo;

public sealed partial class MongoStore
{
    private sealed record RootResultWrite(Contract.BoundScope Scope, string Reference, long Revision, Message Physical,
        string ChangedImage, bool Journal, Func<Contract.ActorHeader, bool> Withholds);

    private async Task<(JobRootCheckpoint Checkpoint, Message Result)?> NextRootJobResultAsync(IClientSessionHandle tx,
        Contract.BoundScope scope, string reference, Func<Contract.ActorHeader, bool> withholds, CancellationToken token)
    {
        var checkpoint = await ReadJobRootCheckpointAsync(tx, scope, reference, token);
        if (checkpoint is null || checkpoint.Results.Count == 0 || checkpoint.Suspended ||
            withholds(PublicRootHeader(scope.Tenant, reference, checkpoint.Image)) ||
            await NextRootControlAsync(tx, scope.Tenant, reference, token, withholds) is not null) return null;
        return (checkpoint, checkpoint.Results[0]);
    }

    internal async Task<Committed> ApplyJobRootResultAsync(Contract.BoundScope scope, string reference, InboxKey selected,
        long expected, PartitionFence fence, TimeSpan lease, Func<Contract.ActorHeader, bool> withholds,
        Func<Contract.ActorHeader, InstanceRow, Message, CancellationToken, ValueTask<TurnCommit>> receive, CancellationToken token = default)
    {
        if (!_options.ScopedJobResume) throw new NotSupportedException("Result application requires the ordered resume profile.");
        using var session = await _client.StartSessionAsync(cancellationToken: token);
        var prepared = await session.WithTransactionAsync(async (tx, ct) =>
        {
            var next = await NextRootJobResultAsync(tx, scope, reference, withholds, ct);
            if (next is not { } work || work.Result.InboxKey != selected || work.Result.Target.Partition != fence.Partition ||
                work.Checkpoint.Image.Revision != expected) return default;
            var marker = await _meta.Find(tx, PartitionMarker).Project(new BsonDocument("rootIssuer", 1)).SingleAsync(ct);
            var handle = FoundationRootCreator.MessageHandle(marker["rootIssuer"].AsBsonBinaryData.Bytes, "inbox:" + work.Result.Id);
            return (Image: work.Checkpoint.Image, Physical: work.Result, Public: work.Result with { Id = handle, StorageId = work.Result.Id });
        }, Transaction, token);
        if (prepared.Image is not { } image) return new(false, 0, []);
        var before = new InstanceRow(image.Actor, image.Model, image.Definition, InstanceStatus.Running, image.State ?? "null",
            image.Revision, null, Jobs: image.Jobs, StateVersion: image.StateVersion, Creation: image.Creation, StartIntent: image.StartIntent)
            { FoundationNullState = image.State is null, NextJobGeneration = image.NextJobGeneration };
        var turn = await receive(PublicRootHeader(scope.Tenant, reference, image), before, prepared.Public, token);
        var consumed = new JobRegistration(prepared.Physical.Read<JobFinished>().Key, prepared.Physical.JobGeneration);
        var remaining = JobRegistry.Write(JobRegistry.Read(before.Jobs).Where(job => job != consumed).ToList());
        if (remaining is null || turn.Row is not { } row || turn.Consumed is not [var key] || key != selected ||
            row != (before with { Revision = checked(expected + 1), State = row.State, FoundationNullState = row.FoundationNullState, Jobs = remaining }) ||
            row.FoundationNullState && row.State != "null" || turn.Done.Count != 0 || turn.Sent.Count != 0 ||
            turn.Subscribed.Count != 0 || turn.Unsubscribed.Count != 0 ||
            turn != new TurnCommit(row.Id, row, expected, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed, turn.Unsubscribed, turn.Journal)
                { FoundationHeader = turn.FoundationHeader })
            throw new NotSupportedException("The running result checkpoint must consume one registered completion and retain its other jobs.");
        var nextHeader = turn.FoundationHeader ?? new FoundationHeaderChange(image.TypeData, image.Labels);
        var labels = nextHeader.Labels.ToDictionary(StringComparer.Ordinal);
        if (!FoundationMetadataLimits.FitsContent(nextHeader.TypeData, FoundationMetadataLimits.TypeDataBytes) || labels.Count > 4 ||
            labels.Any(p => !FoundationMetadataLimits.FitsName(p.Key, true) || !FoundationMetadataLimits.FitsName(p.Value, true)))
            throw new StoreException(Failure.Definite, "The result checkpoint header exceeds the supported limits.");
        if (turn.Journal is { } journal)
        {
            using var parsed = System.Text.Json.JsonDocument.Parse(journal);
            if (parsed.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array)
                throw new StoreException(Failure.Definite, "The result journal must be an array of entries.");
        }
        var changed = image with { Revision = row.Revision, State = row.FoundationNullState ? null : row.State, Jobs = remaining,
            TypeData = nextHeader.TypeData, Labels = labels };
        var write = new RootResultWrite(scope, reference, expected, prepared.Physical, DurableKeyJson.Write(changed), turn.Journal is not null, withholds);
        // The scoped step counts the result and row updates. The existing fenced batch assigns journal position.
        var unit = new TurnCommit(row.Id, row, expected, [], [], [], [], [], turn.Journal);
        return await CommitAsync(new(fence.Partition, fence.Epoch, fence.Position, lease, false, [unit], [], []),
            null, null, token, application: write);
    }

    private async Task<bool> StageResultApplicationAsync(IClientSessionHandle tx, RootResultWrite write,
        List<BulkWriteModel> models, List<Check> checks, CancellationToken token)
    {
        var next = await NextRootJobResultAsync(tx, write.Scope, write.Reference, write.Withholds, token);
        if (next is not { } work || work.Checkpoint.Image.Revision != write.Revision || work.Result != write.Physical) return false;
        var binding = new BsonDocument { { "tenant", write.Scope.Tenant }, { "rootRef", write.Reference } };
        var match = new BsonDocument(binding) { { "_id", work.Result.Target.Id }, { "partition", work.Result.Target.Partition }, { "revision", write.Revision } };
        var changed = await _instances.Find(tx, match).SingleAsync(token);
        changed["rootImage"] = write.ChangedImage;
        changed["revision"] = checked(write.Revision + 1);
        changed["journalRevision"] = write.Journal ? changed["revision"] : work.Checkpoint.Journal.Revision;
        if (changed.ToBson().Length > 16 * 1024 * 1024)
            throw new StoreException(Failure.Definite, "The result checkpoint exceeds the MongoDB document budget.");
        checks.Add(new(models.Count, false, 1, CheckKind.Count));
        models.Add(new BulkWriteReplaceOneModel<BsonDocument>(_instances.CollectionNamespace, match, changed));
        checks.Add(new(models.Count, true, 1, CheckKind.Count));
        models.Add(new BulkWriteDeleteOneModel<BsonDocument>(_messages.CollectionNamespace,
            new BsonDocument(binding) { { "_id", InboxId(work.Result.InboxKey) }, { "done", false } }));
        return true;
    }
}
