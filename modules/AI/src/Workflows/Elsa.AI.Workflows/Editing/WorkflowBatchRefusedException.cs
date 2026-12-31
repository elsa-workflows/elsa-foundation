namespace Elsa.AI.Workflows.Editing;

/// <summary>Refuses a whole batch. The message is for the model: it names the operation at fault and says that nothing changed.</summary>
internal sealed class WorkflowBatchRefusedException(string code, string problem, int status) : Exception(problem + " The whole batch was refused and nothing changed.")
{
    public const string SchemaInvalid = "assistant.workflow.batch.schema_invalid";
    public const string ReferenceInvalid = "assistant.workflow.batch.reference_invalid";
    public const string ClarificationRequired = "assistant.workflow.batch.clarification_required";
    public const string CredentialLiteral = "assistant.workflow.batch.credential_literal";
    public const string ExpressionUnsupported = "assistant.workflow.batch.expression_unsupported";
    public const string NotEditable = "assistant.workflow.batch.target_not_editable";
    public const string StructureRequired = "assistant.workflow.batch.structure_required";

    public string Code { get; } = code;
    public int Status { get; } = status;

    /// <summary>The arguments don't follow the tool's input schema.</summary>
    public static WorkflowBatchRefusedException Schema(string problem) => new(SchemaInvalid, problem, 400);

    public static WorkflowBatchRefusedException Schema(int index, string? kind, string problem) =>
        Schema($"Operation {index}" + (kind is null ? "" : $" ({WorkflowBatchText.Clip(kind, 32)})") + $": {problem}");

    public static WorkflowBatchRefusedException Schema(WorkflowBatchOperation operation, string problem) => Schema(operation.Index, operation.Kind, problem);

    /// <summary>The operation names something it can't act on.</summary>
    public static WorkflowBatchRefusedException Reference(WorkflowBatchOperation operation, string problem) =>
        new(ReferenceInvalid, $"Operation {operation.Index} ({operation.Kind}): {problem}", 422);

    /// <summary>Only the user can say what is meant.</summary>
    public static WorkflowBatchRefusedException Clarify(WorkflowBatchOperation operation, string problem) =>
        new(ClarificationRequired, $"Clarification needed for operation {operation.Index} ({operation.Kind}): {problem}", 422);
}
