using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Persistence.Sqlite;

public static partial class SqliteEmbeddedHosting
{
    internal static async ValueTask<FoundationChildBirthProof> ConfirmChildBirthAsync(string path,
        ActorCore.BoundScope scope, ActorCore.ActorRef child, string issuance, CancellationToken token)
    {
        using var file = AcquireFile(path);
        EngineDb Open() => new EngineDb(file.Options);
        return await EfStore.ConfirmRootChildBirthAsync(Open, scope, child, issuance, token);
    }

    internal static ActorCore.IActorReads CreateFoundationReads(string databasePath, int pageSize = 100)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfEqual(pageSize, int.MaxValue);
        using var file = AcquireFile(databasePath);
        return new SqliteEmbeddedReads(file.Path, pageSize);
    }

    internal static async ValueTask<T> RunRetentionPolicyAsync<T>(string path,
        Func<EfStore, Task<T>> operation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var file = AcquireFile(path);
            EngineDb Open() => new EngineDb(file.Options);
            return await operation(new EfStore(Open));
        }
        catch (SqliteException error) when (error.SqliteErrorCode is 5 or 6)
        {
            token.ThrowIfCancellationRequested();
            throw new TimeoutException("The SQLite retention policy could not acquire a store lock.", error);
        }
    }

    private sealed class SqliteEmbeddedReads(string path, int pageSize)
        : ActorCore.IActorReads, Contract.IActorTerminalOutputReads, ActorCore.IActorSequencedJournalReads, Contract.IActorPlaybackReads,
          ActorCore.IActorParkInboxReads, Contract.IActorRecordedValues, ICommittedRootStateReads,
          ActorCore.IActorCommittedStateReads, ActorCore.IActorCommittedRetirementReads, IPendingRootStartReads
    {
        public ValueTask<IReadOnlyList<PendingRootStartHeader>> ReadPendingStartsAsync(ActorCore.BoundScope scope,
            string? after, int limit, CancellationToken token) =>
            ReadAsync(reads => reads.ReadPendingStartsAsync(scope, after, limit, token), token, normalizeLockTimeout: true);

        ValueTask<bool> ActorCore.IActorCommittedRetirementReads.HasCommittedRetirementAsync(ActorCore.BoundScope scope,
            ActorCore.ActorRef actor, CancellationToken cancellationToken) =>
            ReadAsync(reads => reads.HasCommittedRetirementAsync(scope, actor, cancellationToken), cancellationToken, normalizeLockTimeout: true);

        ValueTask<ActorCore.CommittedActorCheckpoint?> ActorCore.IActorCommittedStateReads.ReadCommittedStateAsync(ActorCore.BoundScope scope,
            ActorCore.ActorRef actor, CancellationToken cancellationToken) =>
            ReadAsync(reads => reads.ReadInspectedStateAsync(scope, actor, cancellationToken), cancellationToken, normalizeLockTimeout: true);

        public ValueTask<bool> CanRetryParkDeliveryAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor, string selection,
            CancellationToken cancellationToken = default) =>
            ReadAsync(reads => reads.CanRetryParkDeliveryAsync(scope, actor, selection, cancellationToken),
                cancellationToken, normalizeLockTimeout: true);

        public ValueTask<ActorCore.Page<ActorCore.ParkInboxEntry>?> ReadParkInboxAsync(ActorCore.BoundScope scope,
            ActorCore.ActorRef actor, string selection, ActorCore.PageToken? from = null, CancellationToken cancellationToken = default) =>
            ReadAsync(reads => reads.ReadParkInboxAsync(scope, actor, selection, from, cancellationToken),
                cancellationToken, normalizeLockTimeout: true);

        public ValueTask<Contract.ActorPlaybackPage?> ReadPlaybackAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor,
            Contract.ActorPlaybackQuery query, CancellationToken cancellationToken = default) =>
            ReadAsync(reads => reads.ReadPlaybackAsync(scope, actor, query, cancellationToken), cancellationToken, normalizeLockTimeout: true);

        public ValueTask<ActorCore.ActorSequencedJournalPage?> ReadSequencedJournalAsync(ActorCore.BoundScope scope,
            ActorCore.ActorRef actor, long afterSequence, long? upperSequence, int limit, CancellationToken cancellationToken = default) =>
            ReadAsync(reads => reads.ReadSequencedJournalAsync(scope, actor, afterSequence, upperSequence, limit, cancellationToken),
                cancellationToken, normalizeLockTimeout: true);

        public ValueTask<IReadOnlyList<Contract.ActorRecordedValue>> ListRecordedValuesAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor,
            string activityExecution, CancellationToken token) =>
            ReadAsync(reads => reads.ListRecordedValuesAsync(scope, actor, activityExecution, token), token, normalizeLockTimeout: true);

        public ValueTask<Contract.ActorRecordedValuePayload?> ReadRecordedValueAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor,
            string activityExecution, long revision, int ordinal, string subject, string correlation, CancellationToken token) =>
            ReadAsync(reads => reads.ReadRecordedValueAsync(scope, actor, activityExecution, revision, ordinal, subject, correlation, token),
                token, normalizeLockTimeout: true);

        public ValueTask<bool> EraseRecordedValueAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor, string activityExecution, long revision,
            int ordinal, CancellationToken token) =>
            ReadAsync(reads => reads.EraseRecordedValueAsync(scope, actor, activityExecution, revision, ordinal, token), token, normalizeLockTimeout: true);

        public ValueTask<int> ExpireRecordedValuesAsync(ActorCore.BoundScope scope, CancellationToken token) =>
            ReadAsync(reads => reads.ExpireRecordedValuesAsync(scope, token), token, normalizeLockTimeout: true);

        public ValueTask<Contract.ActorTerminalOutput?> ReadTerminalOutputAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor,
            long endedAt, bool includeValues, CancellationToken cancellationToken = default) =>
            ReadAsync(reads => reads.ReadTerminalOutputAsync(scope, actor, endedAt, includeValues, cancellationToken), cancellationToken);

        public ValueTask<ActorCore.ActorView?> GetAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor, CancellationToken cancellationToken = default) =>
            ReadAsync(reads => reads.GetAsync(scope, actor, cancellationToken), cancellationToken, normalizeLockTimeout: true);

        public async ValueTask<(string TypeData, string? State, ActorCore.ActorStatus Status)?> ReadCommittedStateAsync(
            ActorCore.BoundScope scope, ActorCore.ActorRef actor, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(scope);
            if (!scope.IsHostIsolated) return null;
            return await ReadAsync(reads => reads.ReadCommittedStateAsync(scope, actor, cancellationToken),
                cancellationToken, normalizeLockTimeout: true);
        }

        public ValueTask<ActorCore.Page<ActorCore.DeliveryView>> InboxAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor,
            ActorCore.PageToken? from = null, CancellationToken cancellationToken = default) =>
            ReadAsync(reads => reads.InboxAsync(scope, actor, from, cancellationToken), cancellationToken);

        public ValueTask<ActorCore.Page<ActorCore.ActorView>> ListAsync(ActorCore.BoundScope scope, ActorCore.ActorQuery query,
            ActorCore.PageToken? from = null, CancellationToken cancellationToken = default) =>
            ReadAsync(reads => reads.ListAsync(scope, query, from, cancellationToken), cancellationToken,
                normalizeLockTimeout: true);

        public ValueTask<ActorCore.Page<ActorCore.JournalEntry>> TailAsync(ActorCore.BoundScope scope, ActorCore.ActorRef actor,
            ActorCore.PageToken? from = null, CancellationToken cancellationToken = default) =>
            ReadAsync(reads => reads.TailAsync(scope, actor, from, cancellationToken), cancellationToken);

        private async ValueTask<T> ReadAsync<T>(Func<RootReads, ValueTask<T>> read, CancellationToken token,
            bool normalizeLockTimeout = false)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var file = AcquireFile(path);
                EngineDb Open() => new EngineDb(file.Options);
                var cursor = await new RootAdmission(Open, TimeSpan.Zero).OpenJournalCursorAsync(token);
                var store = new EfStore(Open);
                return await read(store.OpenRootReads(cursor, pageSize));
            }
            catch (SqliteException error) when (normalizeLockTimeout && error.SqliteErrorCode is 5 or 6)
            {
                token.ThrowIfCancellationRequested();
                throw new TimeoutException("The SQLite reader could not acquire its read lock.", error);
            }
        }
    }
}
