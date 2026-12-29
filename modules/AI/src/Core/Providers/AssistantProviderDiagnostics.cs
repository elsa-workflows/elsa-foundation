namespace Elsa.AI.Core.Providers;

public sealed record AssistantProviderDiagnostics(
    string ProviderId,
    bool IsAvailable,
    string Status,
    AssistantProviderKind Kind,
    IReadOnlyCollection<AssistantProviderOperation> SupportedOperations,
    AssistantProviderRiskProfile RiskProfile,
    IReadOnlyDictionary<string, string> Metadata);

public enum AssistantProviderKind
{
    ProviderSdkBinding,
    AssistantHarnessProvider
}

public enum AssistantProviderOperation
{
    Chat,
    Streaming,
    ToolApproval,
    RunStatus,
    Artifacts,
    Skills,
    Memory,
    FileUpload
}

public enum AssistantProviderRiskProfile
{
    ReadOnly,
    ReviewRequired,
    SandboxedExecution,
    PrivilegedExecution
}
