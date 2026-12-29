using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>Lets a registered module refuse unsupported compiled input material during host admission.</summary>
public interface IRegisteredActivityInputValidator
{
    (string Input, string Reason)? Validate(ExecutableNode node);
}
