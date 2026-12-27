using Elsa.Actors.Core;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.WorkflowJournalProjector;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Stages workflow facts at the provider's journal positions before adding any playback statements.</summary>
internal sealed class PlaybackBatch
{
    private static readonly IActorJournalProjector Projector = new WorkflowJournalProjector();
    private readonly List<object?[]> _candidates = [];
    private readonly List<object?[]> _gaps = [];

    internal IReadOnlyList<object?[]> Gaps => _gaps;

    internal static void Write(OwnedCommand command, CommitDialect dialect, IEnumerable<JournalAppend> journal) =>
        Stage(Projector, journal).AppendTo(command, dialect);

    internal static PlaybackBatch Stage(IActorJournalProjector projector, IEnumerable<JournalAppend> journal)
    {
        var batch = new PlaybackBatch();
        foreach (var append in journal)
        {
            var stager = new ActorRowStager(typeof(PlaybackCandidate), fact => batch.Add(append, fact), typeof(PlaybackInvalidSlot));
            try { projector.Project(append.Row, stager); }
            finally { stager.Close(); }
        }
        return batch;
    }

    private void Add(JournalAppend append, object fact)
    {
        switch (fact)
        {
            case PlaybackCandidate entry when entry.Slot >= 0 && entry.Slot < append.Row.EntryCount:
                _candidates.Add([append.Partition, append.Position, entry.Slot, entry.Activity, entry.Observation, entry.Parent]);
                break;
            case PlaybackInvalidSlot gap when gap.Slot >= 0 && gap.Slot < append.Row.EntryCount:
                _gaps.Add([append.Partition, append.Position, gap.Slot]);
                break;
            default:
                throw new InvalidOperationException("The playback row must identify an entry in this journal append.");
        }
    }

    private void AppendTo(OwnedCommand command, CommitDialect dialect)
    {
        SetColumn Column(string column, string? name = null) => new(name ?? column, command.Column<JournalEntity>(column));
        if (_candidates.Count != 0)
        {
            SetColumn[] columns = [Column("Partition"), Column("Position"), Column("Partition", "Slot"),
                Column("Actor", "Activity"), Column("Entries", "Observation"), Column("Actor", "Parent")];
            var source = dialect.Set(command, "f", columns, _candidates);
            dialect.Free(command, EfStore.PlaybackRows(dialect, source));
            dialect.Free(command, EfStore.PlaybackScopeRowsFromWriter(dialect, source));
        }
        if (Gaps.Count != 0)
            dialect.Free(command, EfStore.PlaybackInvalidMarks(dialect.Set(command, "i",
                [Column("Partition"), Column("Position"), Column("Partition", "Slot")], Gaps)));
    }
}
