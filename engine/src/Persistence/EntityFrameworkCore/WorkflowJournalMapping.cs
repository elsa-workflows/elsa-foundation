using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.WorkflowJournalProjector;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal static class WorkflowJournalMapping
{
    internal static readonly JournalProjection Projection = Create(new WorkflowJournalProjector());

    internal static JournalProjection Create(Elsa.Actors.Core.IActorJournalProjector projector) => new(projector,
        JournalMapping.For<PlaybackCandidate>("f", c => c.Slot,
            [("Activity", false, c => c.Activity), ("Observation", true, c => c.Observation), ("Parent", false, c => c.Parent)],
            PlaybackWriter.PlaybackRows, PlaybackWriter.PlaybackScopeRowsFromWriter)
            .WithBatchedWrite(PlaybackWriter.PlaybackBatch, PlaybackWriter.PlaybackScopeRowsFromWriter),
        JournalMapping.For<PlaybackInvalidSlot>("i", g => g.Slot, [], (_, source) => PlaybackWriter.PlaybackInvalidMarks(source)));
}
