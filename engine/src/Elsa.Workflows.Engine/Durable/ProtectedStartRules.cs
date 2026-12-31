namespace Elsa.Workflows.Engine.Durable;

internal static class ProtectedStartRules
{
    /// <summary>The operation of the start that an Event target asks for. An Event target starts one workflow.</summary>
    internal static string EventOperation(string target) => "~prepared-event-start/1:" + target;
}
