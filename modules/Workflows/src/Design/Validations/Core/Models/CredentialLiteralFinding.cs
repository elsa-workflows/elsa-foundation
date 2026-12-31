using Elsa.Activities.Design.Core.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations.Core.Credentials;

namespace Elsa.Workflows.Design.Validations.Core.Models;

/// <summary>
/// The one shape of a credential-literal refusal, shared by the design-time validator and
/// publication: the input's path, the rule identifier as its type, and a message that starts with the rule identifier,
/// so every surface that shows only messages still carries it. Nothing here receives the bound value.
/// </summary>
public static class CredentialLiteralFinding
{
    /// <summary>The finding for input <paramref name="referenceKey"/>, named <paramref name="inputName"/>, of node <paramref name="nodeId"/>.</summary>
    public static ValidationError For(string nodeId, string referenceKey, string inputName) => new(
        Path: $"{nodeId}/inputs/{referenceKey}",
        Type: CredentialInputBinding.RuleId,
        Message: $"{CredentialInputBinding.RuleId}: input '{inputName}' on activity '{nodeId}' holds a credential and accepts only a secret reference.");

    /// <summary>
    /// What the credential-literal rule refuses in <paramref name="state"/>, the binding of <paramref name="input"/> on node
    /// <paramref name="nodeId"/>: any value of a credential input but a secret reference, the credential entries of a map, and a
    /// map that can't be read.
    /// </summary>
    public static IEnumerable<ValidationError> Find(string nodeId, InputDefinition input, ArgumentState state)
    {
        if (input.IsCredential == true && !CredentialInputBinding.IsAccepted(isCredential: true, state))
            yield return For(nodeId, input.ReferenceKey, input.Name);

        var keys = CredentialMapBinding.FindCredentialKeys(input.CredentialKeys, state);
        if (keys is { Count: 0 })
            yield break;

        var problem = keys is null
            ? "contains text that can't be read (half of a surrogate pair), so it can't be checked for credentials. Remove that text."
            : $"sets a credential ({string.Join(", ", keys)}). " +
              "Remove it and select a connection on the activity, so that the credential stays out of the workflow.";
        yield return new(
            Path: $"{nodeId}/inputs/{input.ReferenceKey}",
            Type: CredentialInputBinding.RuleId,
            Message: $"{CredentialInputBinding.RuleId}: input '{input.Name}' on activity '{nodeId}' {problem}");
    }

    /// <summary>
    /// <paramref name="finding"/> with the workflow it was found in appended to its message, for an entry point whose one
    /// request spans several workflows, where a node id alone may be ambiguous. The path and type are unchanged, and the
    /// message still starts with the rule identifier.
    /// </summary>
    public static ValidationError Located(ValidationError finding, string location) =>
        finding with { Message = $"{finding.Message} Found in {location}." };
}
