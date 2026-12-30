using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.WorkflowJournalProjector;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static partial class PlaybackChecks
{
    private static void CheckProjectionBoundary()
    {
        JournalProbe.Append[] journal =
        [
            new(3, 5, new("3/one", 7, "[null,null]", 2)),
            new(1, 5, new("1/other", 2, "null", 1)),
            new(3, 8, new("3/last", 1, "[]", 1))
        ];
        var observed = new List<ActorJournalRow>();
        IActorRowStager? previous = null;
        var gap = new PlaybackInvalidSlot(0);
        var batch = JournalProbe.Stage(WorkflowJournalMapping.Create(new ProbeProjector((row, rows) =>
        {
            if (previous is not null)
                Require(Refused(() => previous.Stage(gap)), "the preceding append no longer accepts rows");
            previous = rows;
            observed.Add(row);
            Require(Refused(() => rows.Stage("unknown")) && Refused(() => rows.Stage<object>(gap)),
                "only exact registered playback row types are accepted");
            Require(Refused(() => rows.Stage(new PlaybackInvalidSlot(-1))) &&
                    Refused(() => rows.Stage(new PlaybackCandidate((int)row.EntryCount, "a", "{}", null))),
                "staged slots must belong to the current append");
            rows.Stage(gap);
        })), journal);
        Require(observed.SequenceEqual(journal.Select(append => append.Row)), "projection preserves append order");
        Require(batch.Gaps.Select(g => ((int)g[0]!, (long)g[1]!, (int)g[2]!))
                .SequenceEqual([(3, 5L, 0), (1, 5L, 0), (3, 8L, 0)]),
            "the provider binds each gap to its own partition, assigned position and slot");
        Require(Refused(() => previous!.Stage(gap)), "the last append closes its stager");

        var failure = new InvalidOperationException("stop projection");
        observed.Clear();
        try
        {
            JournalProbe.Stage(WorkflowJournalMapping.Create(new ProbeProjector((row, rows) =>
            {
                observed.Add(row);
                previous = rows;
                rows.Stage(gap);
                throw failure;
            })), journal);
            throw new InvalidOperationException("A failed projector returned a batch.");
        }
        catch (InvalidOperationException error) when (error == failure)
        {
            Require(observed.Count == 1 && Refused(() => previous!.Stage(gap)),
                "projection failure stops the batch and closes the stager");
        }

        static bool Refused(Action stage)
        {
            try { stage(); return false; }
            catch (InvalidOperationException) { return true; }
        }
    }

    private sealed class ProbeProjector(Action<ActorJournalRow, IActorRowStager> project) : IActorJournalProjector
    {
        public void Project(ActorJournalRow journal, IActorRowStager rows) => project(journal, rows);
    }
}
