namespace Elsa.Weaver.Core.Providers;

public sealed record WeaverProviderDiagnostics(
    string ProviderId,
    bool IsAvailable,
    string Status,
    WeaverProviderKind Kind,
    IReadOnlyCollection<WeaverProviderOperation> SupportedOperations,
    WeaverProviderRiskProfile RiskProfile,
    IReadOnlyDictionary<string, string> Metadata);

public enum WeaverProviderKind
{
    ProviderSdkBinding,
    WeaverHarnessProvider
}

public enum WeaverProviderOperation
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

public enum WeaverProviderRiskProfile
{
    ReadOnly,
    ReviewRequired,
    SandboxedExecution,
    PrivilegedExecution
}
