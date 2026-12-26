using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Publishing.Core.Services;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Values;
using Xunit;

namespace Elsa.Workflows.Publishing.Api.Tests;

/// <summary>
/// Fixed current hashes for a node binding every whole-value source kind. Regenerated once by S-9 before the first stable release.
/// </summary>
public sealed class WholeValueBindingHashTests
{
    internal const string ExpectedNodePayloadHash = "sha256:116e8c7cccc8a3e2d2dda14a107922899a48ed0c18cf4ff42429e120909e97b2";
    internal const string ExpectedExecutableHash = "sha256:8ace1376d56d2ffa2fe41fc2c7942a58c2cc88f7ef747c3f60db2d86fc07f0e7";
    internal const string ExpectedTemplateHash = "sha256:76ed438e2d5b8a849a08bdb82bd0884be0be0d68dd37785203dbaa719b42326a";

    [Fact]
    public void Every_whole_value_kind_keeps_its_node_payload_hash() =>
        AssertHash(ExpectedNodePayloadHash, new WorkflowExecutableHasher().ComputeHash(Node()));

    [Fact]
    public void Every_whole_value_kind_keeps_its_behavioural_executable_hash() =>
        AssertHash(ExpectedExecutableHash, new WorkflowExecutableHasher().ComputeHash(Node(),
            new WorkflowExecutableInputContract(WorkflowExecutableInputContract.CurrentVersion, []), []));

    [Fact]
    public void Every_whole_value_kind_keeps_its_template_behaviour_hash() =>
        AssertHash(ExpectedTemplateHash, ScopedActivityResultHashTests.TemplateHash(Node()));

    internal static void AssertHash(string expected, string actual) => Assert.True(expected == actual,
        $"JSON hash golden: Expected={expected}; Actual={actual}. From Elsa 4's first stable release, this hash is frozen and changes require an explicit decision.");

    private static readonly ValueTypeDescriptor Text = new("String");

    internal static IReadOnlyDictionary<string, RuntimeInputBinding> WholeValueBindings() => new Dictionary<string, RuntimeInputBinding>
    {
        ["literal"] = new("literal", Text, ValueProtectionPolicy.InstanceInline, RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(Text, JsonSerializer.SerializeToElement("hello"), ValueProtectionPolicy.InstanceInline)),
        ["request"] = new("request", Text, ValueProtectionPolicy.InstanceInline, RuntimeInputBindingSource.WorkflowRequest,
            workflowRequest: new RuntimeWorkflowRequestReference("customer", "customer.id")),
        ["variable"] = new("variable", Text, ValueProtectionPolicy.InstanceInline, RuntimeInputBindingSource.VariableRead,
            variable: new RuntimeVariableReference("customer", "workflow")),
        ["scoped-result"] = new("scoped-result", Text, ValueProtectionPolicy.InstanceInline, RuntimeInputBindingSource.ActivityResult,
            activityResult: new RuntimeActivityResultReference("producer", "$result", "scope:root", isOptional: true)),
        ["result"] = new("result", Text, ValueProtectionPolicy.InstanceInline, RuntimeInputBindingSource.ActivityResult,
            activityResult: new RuntimeActivityResultReference("producer", "customer", producerScopeId: null),
            conversionPlan: ValueConversionPlan.Identity(Text, ValueRepresentation.TextValue)),
        ["expression"] = new("expression", Text, ValueProtectionPolicy.InstanceInline, RuntimeInputBindingSource.Expression,
            expression: new RuntimeExpressionBinding("JavaScript", "args.p", parameters: new Dictionary<string, ExpressionParameterBinding>
            {
                ["p"] = new ActivityResultExpressionParameterBinding("producer", "$result")
            })),
        ["secret"] = new("secret", Text, new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: true, requiresEncryption: true),
            RuntimeInputBindingSource.SecretRead, secret: new RuntimeSecretReference("api-key", "text"))
    };

    internal static ExecutableNode Node(IReadOnlyDictionary<string, RuntimeInputBinding>? bindings = null) => new(
        executableNodeId: "node-consumer",
        authoredActivityId: "consumer",
        activityType: "Tests.Consumer",
        activityTypeVersion: "1.0.0",
        descriptorType: "clr",
        descriptorPayload: JsonSerializer.SerializeToElement(new { type = "Tests.Consumer" }),
        inputBindings: bindings ?? WholeValueBindings(),
        metadata: new Dictionary<string, string>());
}
