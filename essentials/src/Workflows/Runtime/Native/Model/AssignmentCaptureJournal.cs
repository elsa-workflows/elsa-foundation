using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kernel.Native;

internal sealed record AssignmentCaptureSelection(string WorkflowId, string Variable);

// The experiment uses a separate wire marker. The structural history projector only reads its own records.
internal sealed class AssignmentCaptureJournal(AssignmentCaptureSelection selection)
{
    internal const string Marker = "NativeAssignmentCapture";
    internal const int TurnByteBudget = 4 * 1024;
    private int remainingBytes = TurnByteBudget;
    private bool exhausted;

    internal bool Selects(Workflow workflow, string name) =>
        !exhausted && workflow.Id == selection.WorkflowId && name == selection.Variable && workflow.Variables.ContainsKey(name);

    internal void Record(INativeTurn turn, Frame frame, string name, JsonNode? value)
    {
        var entry = new { marker = Marker, version = 1, frame = frame.Id, activity = frame.Node, variable = name };
        var snapshot = JsonSerializer.SerializeToElement(new { entry, disposition = "captured", value });
        var bytes = Encoding.UTF8.GetByteCount(snapshot.GetRawText());
        if (bytes <= remainingBytes)
        {
            remainingBytes -= bytes;
            turn.RecordAssignmentCapture(snapshot);
            return;
        }

        // Allow one metadata-only entry beyond the payload budget, then stop capturing for this turn.
        exhausted = true;
        turn.RecordAssignmentCapture(JsonSerializer.SerializeToElement(new { entry, disposition = "budgetOmitted" }));
    }
}
