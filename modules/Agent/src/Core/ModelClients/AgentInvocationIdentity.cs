namespace Elsa.Agent.Core.ModelClients;

/// <summary>Native persisted provenance supplied by the runtime, never an authorization grant from a caller.</summary>
public sealed record AgentInvocationIdentity(
    string? TenantId,
    string PersistencePartition,
    string WorkflowExecutionId,
    string ActivityExecutionId,
    string OperationKey,
    string ArtifactId,
    string ArtifactHash,
    string DefinitionVersionId,
    string TemplateHash);
