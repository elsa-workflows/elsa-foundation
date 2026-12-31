namespace Elsa.Agent.Design;

/// <summary>Stable provider/consumer identities, independent of the agent's display name.</summary>
internal static class AgentRuntimeIds
{
    public const string ProviderKey = "elsa.agent";
    public const string ManifestSchema = "1";
    public const string ContinuityManifestSchema = "2";
    public const string ConsumerKey = "elsa.agent";
    public const string DescriptorSchema = "1";
    public const string ContinuityDescriptorSchema = "2";
    public const string SchemaProfile = "elsa.agent.json/1";
    public const string FacadeCapability = "Elsa.Agent.Activities.AgentActivity";
    public const string TurnCapability = "Elsa.Agent.Activities.AgentModelTurn";
}
