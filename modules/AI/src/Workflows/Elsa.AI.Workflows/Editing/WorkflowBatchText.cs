namespace Elsa.AI.Workflows.Editing;

internal static class WorkflowBatchText
{
    public static string Clip(string value, int limit) => value.Length <= limit ? value : value[..limit] + "…";
}
