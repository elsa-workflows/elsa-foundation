using System.Text.Json;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Engine.Model;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class NativeStructuralJournalOutcomeTests
{
    [Theory]
    [InlineData("""{"NativeStructure":1,"Kind":3,"At":1000,"Frame":"f1","Node":"switch","Parent":"f0"}""")]
    [InlineData("""{"NativeStructure":1,"Kind":3,"At":1000,"Frame":"f1","Node":"switch","Parent":"f0","OutcomeNames":null}""")]
    public void Earlier_completion_without_recorded_names_is_still_readable(string entry)
    {
        using var document = JsonDocument.Parse(entry);

        Assert.True(NativeStructuralJournal.Read(document.RootElement, out var record));
        Assert.Equal(NativeJournalKind.Completed, record!.Kind);
        Assert.Null(record.OutcomeNames);

        var history = EngineHistoryJournal.Project("run", 2, 1, 1, entry, 1000);
        Assert.Equal("ActivityCompleted", history!.Name);
        Assert.DoesNotContain("history.outcomeNames", history.Metadata.Keys);
    }

    [Fact]
    public void Explicitly_empty_selection_does_not_invent_Done()
    {
        var recorded = NativeStructuralJournal.Create(NativeJournalKind.Completed, 1000, "f1", "script", "f0") with { OutcomeNames = [] };
        var entry = JsonSerializer.SerializeToElement(recorded);

        Assert.True(NativeStructuralJournal.Read(entry, out var record));
        Assert.Empty(record!.OutcomeNames!);
        Assert.Equal("[]", EngineHistoryJournal.Project("run", 2, 1, 1, entry.GetRawText(), 1000)!.Metadata["history.outcomeNames"]);
    }

    [Theory]
    [InlineData(2044, true)]
    [InlineData(2045, false)]
    public void History_bounds_the_encoded_outcome_metadata_without_losing_the_journal_record(int nameLength, bool included)
    {
        string[] names = [new string('n', nameLength)];
        var entry = JsonSerializer.SerializeToElement(
            NativeStructuralJournal.Create(NativeJournalKind.Completed, 1000, "f1", "switch", "f0") with { OutcomeNames = names });

        Assert.True(NativeStructuralJournal.Read(entry, out var record));
        Assert.Equal(names, record!.OutcomeNames);

        var metadata = EngineHistoryJournal.Project("run", 2, 1, 1, entry.GetRawText(), 1000)!.Metadata;
        Assert.Equal(included, metadata.TryGetValue("history.outcomeNames", out var encoded));
        if (included) Assert.Equal(JsonSerializer.Serialize(names), encoded);
    }
}
