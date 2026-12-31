using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations.Core.Models;

namespace Elsa.Workflows.Design.Validations.Core.Contracts;

/// <summary>
/// Declares <see cref="ICredentialLiteralValidator"/> as a single-implementation replacement contract.
/// </summary>
[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public sealed class CredentialLiteralValidatorReplacementContractAttribute : Attribute;

/// <summary>
/// Finds the bindings of a workflow definition state that the credential-literal rule refuses: a
/// literal, an object, a default request, a value read, an expression, or a <c>Secret</c> binding whose bound payload is
/// not a well-formed secret reference, on an input its activity declares a credential, and a map that sets a key its
/// activity declares a credential, such as an <c>Authorization</c> header.
/// The application-layer writers of workflow state the architecture suite's coverage guard knows of take it: one that
/// refuses a whole request holding one state admits it through <see cref="WorkflowStateAdmission.AdmitAsync"/>, and one
/// that refuses a single item of many, or judges many states before refusing a whole request, reads the findings here.
/// </summary>
/// <remarks>
/// This is a <b>replacement contract</b>, declared by
/// <see cref="CredentialLiteralValidatorReplacementContractAttribute"/>: at most one implementation is meaningful per
/// container. <c>WorkflowDesignValidations</c> registers the default, and a host that composes a second one does not
/// start: shell activation fails with <see cref="Exceptions.MultipleCredentialLiteralValidatorsException"/>, naming every
/// registration, whatever order they were registered in. An implementation
/// judges only the nodes whose activity version the catalog holds, and returns no finding for a node it cannot resolve
/// (publication refuses such a node, because it cannot compile it). A state whose node, resolvable or not, has a missing
/// or null <c>inputs</c> or <c>outputs</c> list cannot be judged at all: an implementation fails closed and returns only
/// one <c>Graph/MalformedArgumentList</c> finding per such list, keyed by <c>{NodeId}/inputs</c> or <c>{NodeId}/outputs</c>.
/// </remarks>
[CredentialLiteralValidatorReplacementContract]
public interface ICredentialLiteralValidator
{
    /// <summary>
    /// Returns one finding per refused binding, each naming the activity node and the input and never the bound value,
    /// or an empty list when <paramref name="state"/> holds none; for a state with a missing argument list, only the
    /// malformed-list findings (see the remarks).
    /// </summary>
    ValueTask<IReadOnlyList<ValidationError>> Validate(WorkflowDefinitionState state, CancellationToken cancellationToken);
}
