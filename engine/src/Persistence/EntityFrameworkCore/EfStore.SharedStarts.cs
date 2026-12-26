using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

// Commits the starts that must land together with their first turn, several per transaction.
public sealed partial class EfStore
{
    // How many starts one shared commit takes. A batch with more commits in several.
    private const int SharedCommitStarts = 16;

    // The batch commits in steps under the same fences. First everything that is not a shared start, in the ordinary
    // commit. Then the shared starts, up to SharedCommitStarts per transaction, whatever publications they start: the
    // Runtime protection locks the rows of each publication in that one transaction (#6350). A refused step of several
    // publications tries again with one step per publication. Each step moves the fences by its own journal rows, and the
    // next step starts there.
    // Until a step has landed, a failure is the batch's failure and the owner may offer the batch again. After that the
    // batch can no longer be offered again as a whole: a later step that fails leaves an unknown outcome, and the owner
    // recovers from the store. A shared step that is refused refuses its own starts and nothing else. Every step is
    // checked against the lease budget counted from when the batch was sent, so a step that comes too late refuses its
    // starts and does not commit past the lease.
    // A start that waits sends its timer, so a step of starts inserts messages too. The owner reads the insert
    // sequences of a batch in the order it submitted the turns ("submitted"), which is not the order of the steps.
    private async ValueTask<Committed> CommitWithSharedStartsAsync(CommitBatch batch, RootCheckpoints checkpoints,
        InlineRootCheckpoint[] shared, IReadOnlyDictionary<string, InlineRootResult>? prepared, string[] submitted,
        long sentAt, CancellationToken token, PinnedCommit? pinned = null)
    {
        var starts = shared.Select(command => command.Stage.Actor).ToHashSet(StringComparer.Ordinal);
        var sequences = batch.Turns.Any(turn => turn.Sent.Count > 0 && starts.Contains(turn.Instance))
            ? new Dictionary<string, ArraySegment<long>>(StringComparer.Ordinal) : null;
        var refusals = prepared is null ? new Dictionary<string, InlineRootResult>(StringComparer.Ordinal)
            : new Dictionary<string, InlineRootResult>(prepared, StringComparer.Ordinal);
        // Two attempts of one operation can reach one batch, for example a keyed Execute retried while its first attempt
        // runs. One receipt admits one of them. The others are refused here, without a reason, so durable admission
        // answers them from that receipt: in one statement the second receipt row would fail the whole batch.
        var operations = new HashSet<(string, string)>();
        var kept = new List<InlineRootCheckpoint>(shared.Length);
        foreach (var command in shared)
            if (operations.Add((command.Stage.Tenant, command.Stage.Operation))) kept.Add(command);
            else refusals[command.Stage.Actor] = new(InlineRootDisposition.Refused);
        if (kept.Count != shared.Length) shared = [.. kept];
        var current = batch;
        Committed? landed = null;

        var others = checkpoints.Commands.Where(command => command is not InlineRootCheckpoint { SharedStart: not null }).ToArray();
        var otherTurns = batch.Turns.Where(turn => !starts.Contains(turn.Instance)).ToArray();
        if (otherTurns.Length > 0 || others.Length > 0)
        {
            var step = current with { Turns = otherTurns };
            landed = await CommitAsync(step, checkpoints with { Commands = others }, sentAt, token, pinned);
            if (!landed.Landed) return landed;
            // The steps of starts use other connections. Give this one back before they begin.
            if (pinned is not null) await pinned.Release();
            Keep(step, landed);
            current = After(current, step);
        }

        var steps = new Stack<InlineRootCheckpoint[]>(shared.Chunk(SharedCommitStarts).Reverse());
        while (steps.TryPop(out var group))
        {
            var actors = group.Select(command => command.Stage.Actor).ToHashSet(StringComparer.Ordinal);
            var step = current with { Turns = [.. batch.Turns.Where(turn => actors.Contains(turn.Instance))] };
            Committed? result;
            try
            {
                result = await CommitSharedInlineAsync(step, checkpoints with { Commands = group, Publications = [] }, sentAt, token);
            }
            catch (Exception error) when (landed is not null &&
                error is not (OperationCanceledException or StoreException { Failure: Failure.Unknown }))
            {
                // An earlier step landed, so the owner must not read this failure as "the batch did not happen".
                throw new StoreException(Failure.Unknown, "a step failed after an earlier step of its batch landed: " + error.Message, error);
            }
            var publications = group.GroupBy(command => (command.SharedStart!.Type, command.SharedStart.TypeData)).ToArray();
            if (result is null && publications.Length > 1)
            {
                // A step of several publications is refused as a whole when one of them no longer matches (retracted,
                // replaced). Each publication then tries again in a step of its own, so the refusal reaches only its
                // own starts. Nothing was written, so the fences have not moved.
                foreach (var publication in publications.Reverse()) steps.Push([.. publication]);
                continue;
            }
            if (result is null)
            {
                // Nothing of these starts exists and the fences have not moved. The cause can lie with the starts (the
                // publication no longer matches, an operation was admitted before, a start is too old) or with the
                // owner (fence or lease lost). No reason is given, because the answer does not say which. An owner
                // that lost its fence or lease has every later step refused the same way, and its next commit fails.
                foreach (var actor in actors) refusals[actor] = new(InlineRootDisposition.Refused);
                continue;
            }
            Keep(step, result);
            landed = landed is null ? result : landed with
            {
                RetiredReplies = [.. landed.RetiredReplies, .. result.RetiredReplies],
                InboxWrites = [.. landed.InboxWrites, .. result.InboxWrites]
            };
            current = After(current, step);
        }

        if (landed is null)
        {
            // Every shared step was refused and nothing else was in the batch. Commit the fences without the starts, as
            // for starts refused during preparation. That commit checks the fences itself: when it lands the owner is
            // sound and the starts are refused, otherwise the owner gives up its generation.
            landed = await CommitAsync(current with { Turns = [] },
                new RootCheckpoints([]), sentAt, token);
            if (!landed.Landed) return landed;
        }
        if (sequences is not null)
            // A refused start wrote nothing and the owner reads no sequences for it. A default segment cannot be enumerated.
            landed = landed with { Seqs = [.. submitted.SelectMany(actor =>
                sequences.TryGetValue(actor, out var written) ? written : ArraySegment<long>.Empty)] };
        return refusals.Count > 0 ? landed with { InlineRefusals = refusals } : landed;

        // One sequence per message a turn sent, in the order the step wrote its turns.
        void Keep(CommitBatch step, Committed result)
        {
            if (sequences is null) return;
            var all = result.Seqs as long[] ?? [.. result.Seqs];
            var at = 0;
            foreach (var turn in step.Turns)
            {
                if (at + turn.Sent.Count > all.Length) break;
                sequences[turn.Instance] = new(all, at, turn.Sent.Count);
                at += turn.Sent.Count;
            }
            if (at != all.Length || step.Turns.Sum(turn => turn.Sent.Count) != all.Length)
                throw new StoreException(Failure.Unknown, "a landed step returned other insert sequences than its turns sent");
        }

        // The batch as the next step sees it: fences moved by the journal rows of the step that landed, and what a
        // batch writes once (the due-depth estimate) already written.
        static CommitBatch After(CommitBatch batch, CommitBatch step)
        {
            if (batch.Fences is null)
                return batch with { Position = batch.Position + step.PositionsIn(batch.Partition), DueBacklog = null };
            var fences = batch.Fences.Select(fence => fence with { Position = fence.Position + step.PositionsIn(fence.Partition) }).ToArray();
            var lowest = fences.MinBy(fence => fence.Partition)!;
            return batch with { Fences = fences, Partition = lowest.Partition, Epoch = lowest.Epoch, Position = lowest.Position, DueBacklog = null };
        }
    }

    // Null when the commit was refused: the protector answered false, and by its contract nothing was committed then.
    private async ValueTask<Committed?> CommitSharedInlineAsync(CommitBatch batch, RootCheckpoints checkpoints,
        long sentAt, CancellationToken token)
    {
        if (!postgres || !OwnedCommit || _inlineStarts?.AtomicPrimary is not { } protect ||
            batch.Seen.Count != 0 || batch.Trial.Count != 0 || batch.Turns.Count != checkpoints.Commands.Count ||
            checkpoints.Commands.Any(command => command is not InlineRootCheckpoint { SharedStart: not null }) ||
            checkpoints.Publications.Count != 0)
            throw RootShape();
        StoreBatchRules.Validate(batch, deferUpdateAliases: true, deferInsertAliases: HasActorAliases, ownedSets: OwnedSetsAvailable,
            supportsJobTrialClear: SupportsJobTrialClear, supportsDueBacklog: SupportsDueBacklog);
        CreationProtocol.RejectUnsupported(batch, physicalRetirement: true);
        CommitClockFacts.RejectUnsupported(batch);
        // The local owners of one database share their first-turn commits (EfStore.SharedCommitGroup.cs).
        if (_inlineStarts.CommitGroup is { } group)
            return await CommitSharedInlineGroupedAsync(group, batch, checkpoints, sentAt, token);
        return await CommitSharedInlineAloneAsync(batch, checkpoints, sentAt, token);
    }

    private async ValueTask<Committed?> CommitSharedInlineAloneAsync(CommitBatch batch, RootCheckpoints checkpoints,
        long sentAt, CancellationToken token)
    {
        if (_inlineStarts?.AtomicPrimary is not { } protect) throw RootShape();
        var waits = Waits(batch);
        var starts = checkpoints.Commands.Cast<InlineRootCheckpoint>().ToArray();
        var offers = starts.Select(command => command.SharedStart!).ToArray();
        Committed staged = new(false, 0, []);
        try
        {
            var accepted = await protect(offers, async (transaction, ct) =>
            {
                staged = await CommitOwnedAsync(batch, waits, sentAt, checkpoints, ct, transaction);
                return staged.Landed;
            }, () => !PastCommitStep(sentAt, batch) && starts.All(start => start.LeaseRemaining?.Invoke() > TimeSpan.Zero), token);
            return accepted && staged.Landed ? staged : null;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested &&
            offers.Skip(1).Any(offer => offer.Type != offers[0].Type || offer.TypeData != offers[0].TypeData))
        {
            // A step of several publications ran out of the protection's budget, which it observes only before COMMIT:
            // nothing landed. As refused, it tries again with one step per publication, so a slow publication delays
            // only its own starts.
            return null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw Classify(error);
        }
    }
}
