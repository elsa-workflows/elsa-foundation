using Elsa.Actors.Core;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.WorkflowJournalProjector;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Stages workflow facts at the provider's journal positions before adding any playback statements.</summary>
internal sealed class PlaybackBatch
{
    private static readonly IActorJournalProjector Projector = new WorkflowJournalProjector();
    private readonly List<object?[]> _candidates = [];
    private readonly List<object?[]> _gaps = [];

    internal static void Write(OwnedCommand command, CommitDialect dialect, IEnumerable<ActorJournalRow> journal) =>
        Stage(Projector, journal).AppendTo(command, dialect);

    internal static PlaybackBatch Stage(IActorJournalProjector projector, IEnumerable<ActorJournalRow> journal)
    {
        var batch = new PlaybackBatch();
        foreach (var row in journal)
        {
            var stager = new ActorRowStager(typeof(PlaybackCandidate), fact => batch.Add(row, fact), typeof(PlaybackInvalidSlot));
            try { projector.Project(row, stager); }
            finally { stager.Close(); }
        }
        return batch;
    }

    private void Add(ActorJournalRow row, object fact)
    {
        switch (fact)
        {
            case PlaybackCandidate entry when entry.Slot >= 0 && entry.Slot < row.EntryCount:
                _candidates.Add([row.Partition, row.Position, entry.Slot, entry.Activity, entry.Observation, entry.Parent]);
                break;
            case PlaybackInvalidSlot gap when gap.Slot >= 0 && gap.Slot < row.EntryCount:
                _gaps.Add([row.Partition, row.Position, gap.Slot]);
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
        if (_gaps.Count != 0)
            dialect.Free(command, EfStore.PlaybackInvalidMarks(dialect.Set(command, "i",
                [Column("Partition"), Column("Position"), Column("Partition", "Slot")], _gaps)));
    }
}
