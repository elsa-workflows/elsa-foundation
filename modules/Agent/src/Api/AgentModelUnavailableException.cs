namespace Elsa.Agent.Api;

internal sealed class AgentModelUnavailableException(Exception? inner = null) : Exception("The selected model connection is unavailable for agents.", inner);
