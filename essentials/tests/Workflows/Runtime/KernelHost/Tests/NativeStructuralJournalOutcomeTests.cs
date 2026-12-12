using System.Text.Json;
using Elsa.Workflows.Runtime.KernelApi;
using Kernel.Native;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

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

        var history = KernelHistoryJournal.Project("run", 2, 1, 1, entry, 1000);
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
        Assert.Equal("[]", KernelHistoryJournal.Project("run", 2, 1, 1, entry.GetRawText(), 1000)!.Metadata["history.outcomeNames"]);
    }
}
