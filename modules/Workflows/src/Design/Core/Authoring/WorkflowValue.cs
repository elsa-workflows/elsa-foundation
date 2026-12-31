using System.Text.Json;
using System.Reflection;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Workflows;

/// <summary>
/// A value that a step reads when the workflow runs: a request property, a variable, an activity's result, an expression or a literal.
/// A workflow class gets its values from the builder.
/// </summary>
public interface IWorkflowValue
{
    /// <summary>What the value reads, so that a step can refuse a value that only exists in another branch.</summary>
    internal IEnumerable<WorkflowValueScope> Scopes { get; }

    internal ArgumentValue Lower(MemberInfo? inputMember);

    /// <summary>The value as a named argument of an expression.</summary>
    internal ExpressionParameterBinding ToExpressionArgument();
}

/// <summary>A workflow value of a type that fits <typeparamref name="T"/>, so that a list of orders is also a sequence of orders.</summary>
public interface IWorkflowValue<out T> : IWorkflowValue;

/// <summary>A value of type <typeparamref name="T"/> that a step reads when the workflow runs.</summary>
public abstract class WorkflowValue<T> : IWorkflowValue<T>
{
    internal virtual IEnumerable<WorkflowValueScope> Scopes => [];
    internal abstract ArgumentValue Lower(MemberInfo? inputMember = null);
    internal abstract ExpressionParameterBinding ToExpressionArgument();

    IEnumerable<WorkflowValueScope> IWorkflowValue.Scopes => Scopes;
    ArgumentValue IWorkflowValue.Lower(MemberInfo? inputMember) => Lower(inputMember);
    ExpressionParameterBinding IWorkflowValue.ToExpressionArgument() => ToExpressionArgument();
}

internal enum WorkflowValueScopeKind
{
    Variable,
    ActivityResult
}

internal readonly record struct WorkflowValueScope(WorkflowValueScopeKind Kind, string ScopeId);

public sealed class WorkflowRequestRead<T> : WorkflowValue<T>
{
    private readonly IReadOnlyList<string> _nestedPath;

    internal WorkflowRequestRead(string memberKey, IReadOnlyList<string> nestedPath)
    {
        MemberKey = memberKey;
        _nestedPath = nestedPath;
    }

    public string MemberKey { get; }

    internal override ArgumentValue Lower(MemberInfo? inputMember = null) => _nestedPath.Count == 0
        ? new(JsonSerializer.SerializeToElement(new { memberKey = MemberKey }, Elsa.Serialization.Core.JsonBaseline.Options), AuthoringExpressionTypes.WorkflowRequest)
        : new(JsonSerializer.SerializeToElement(new { memberKey = MemberKey, memberPath = _nestedPath }, Elsa.Serialization.Core.JsonBaseline.Options), AuthoringExpressionTypes.WorkflowRequestMember);

    internal override ExpressionParameterBinding ToExpressionArgument() => _nestedPath.Count == 0
        ? new WorkflowRequestExpressionParameterBinding(MemberKey)
        : throw new ArgumentException($"An expression cannot take '{MemberKey}.{string.Join('.', _nestedPath)}'. Pass the whole '{MemberKey}', and read '.{string.Join('.', _nestedPath)}' in the expression.");
}

public sealed class VariableRead<T> : WorkflowValue<T>
{
    internal VariableRead(VariableReference authoredReference, string declaringScopeId)
    {
        AuthoredReference = authoredReference;
        DeclaringScopeId = declaringScopeId;
    }

    public string ReferenceKey => AuthoredReference.ReferenceKey;
    public string DeclaringScopeId { get; }

    // Builder visibility uses the lexical path. The authored reference identifies the declaring node.
    internal VariableReference AuthoredReference { get; }
    internal override IEnumerable<WorkflowValueScope> Scopes => [new(WorkflowValueScopeKind.Variable, DeclaringScopeId)];
    internal override ExpressionParameterBinding ToExpressionArgument() => new VariableExpressionParameterBinding(AuthoredReference.DeclaringScopeId, ReferenceKey);

    internal override ArgumentValue Lower(MemberInfo? inputMember = null) => new(
        JsonSerializer.SerializeToElement(new { referenceKey = ReferenceKey, declaringScopeId = AuthoredReference.DeclaringScopeId }, Elsa.Serialization.Core.JsonBaseline.Options),
        AuthoringExpressionTypes.Variable);
}

public sealed class ActivityResultSource<T> : WorkflowValue<T>
{
    internal ActivityResultSource(string producerNodeId, string projectionKey, string producerScopeId)
    {
        ProducerNodeId = producerNodeId;
        ProjectionKey = projectionKey;
        ProducerScopeId = producerScopeId;
    }

    public string ProducerNodeId { get; }
    public string ProjectionKey { get; }
    public string ProducerScopeId { get; }

    internal override IEnumerable<WorkflowValueScope> Scopes => [new(WorkflowValueScopeKind.ActivityResult, ProducerScopeId)];
    internal override ExpressionParameterBinding ToExpressionArgument() => new ActivityResultExpressionParameterBinding(ProducerNodeId, ProjectionKey);

    internal override ArgumentValue Lower(MemberInfo? inputMember = null) => new(
        JsonSerializer.SerializeToElement(new
        {
            producerNodeId = ProducerNodeId,
            projectionKey = ProjectionKey,
            producerScopeId = ProducerScopeId
        }, Elsa.Serialization.Core.JsonBaseline.Options),
        AuthoringExpressionTypes.ActivityResult);
}

public sealed class ExpressionSource<T> : WorkflowValue<T>
{
    private readonly IReadOnlyList<(string Name, IWorkflowValue Value)> _arguments;

    internal ExpressionSource(string language, string source, IReadOnlyList<(string Name, IWorkflowValue Value)> arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        Language = language;
        Source = source;
        _arguments = arguments;
    }

    public string Language { get; }
    public string Source { get; }

    internal override IEnumerable<WorkflowValueScope> Scopes => _arguments.SelectMany(argument => argument.Value.Scopes);

    internal override ArgumentValue Lower(MemberInfo? inputMember = null) => ArgumentValue.FromClr(
        _arguments.Count == 0 ? Source : Definition((inputMember as PropertyInfo)?.PropertyType ?? typeof(T)), Language);

    internal override ExpressionParameterBinding ToExpressionArgument() =>
        throw new ArgumentException("An expression cannot take another expression. Store the first one in a variable, and pass that.");

    // The result type is that of the input that reads it, because publishing compares the two by name.
    private ExpressionDefinition Definition(Type resultType) => new(
        Language,
        Source,
        TypeReferenceFactory.FromClrType(resultType, TypeAliasConvention.CanonicalAlias),
        _arguments.ToDictionary(argument => argument.Name, argument => argument.Value.ToExpressionArgument()),
        JsonSerializer.SerializeToElement(new { }, Elsa.Serialization.Core.JsonBaseline.Options),
        ExpressionCapabilityProfiles.BindingReadonlyV1);
}

internal sealed class LiteralWorkflowValue<T>(T? value) : WorkflowValue<T>
{
    internal override ArgumentValue Lower(MemberInfo? inputMember = null) => ArgumentValue.FromClr(value, AuthoringExpressionTypes.Literal, typeof(T), inputMember);

    internal override ExpressionParameterBinding ToExpressionArgument() =>
        new LiteralExpressionParameterBinding(JsonSerializer.SerializeToElement(value, Elsa.Serialization.Core.JsonBaseline.Options));
}

internal sealed class SecretWorkflowValue : WorkflowValue<string>
{
    private readonly string _name;

    public SecretWorkflowValue(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _name = name;
    }

    internal override ArgumentValue Lower(MemberInfo? inputMember = null) => new(
        JsonSerializer.SerializeToElement(new { name = _name }, Elsa.Serialization.Core.JsonBaseline.Options), CredentialInputBinding.SecretExpressionType);

    internal override ExpressionParameterBinding ToExpressionArgument() =>
        throw new ArgumentException("An expression cannot take a secret, because its result can be recorded. Pass the secret to an input that is marked as a credential.");
}

internal static class AuthoringExpressionTypes
{
    public const string Literal = "Literal";
    public const string Variable = "Variable";
    public const string WorkflowRequest = "WorkflowRequest";
    public const string WorkflowRequestMember = "WorkflowRequestMember";
    public const string ActivityResult = "ActivityResult";
    public const string Default = "Default";
}
