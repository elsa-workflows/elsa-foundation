using System.Text.Json.Serialization;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Services;
using Elsa.Workflows.Runtime.Services.Executables;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed partial class WorkflowExecutableInputValidatorTests
{
    [Fact]
    public void Complete_bag_completes_an_omitted_optional_input_with_null_whatever_its_type()
    {
        var validator = new WorkflowExecutableInputValidator(Registry(("String", typeof(string)), ("Int32", typeof(int)), ("DateTime", typeof(DateTime))));
        var result = validator.Validate(Contract(
            new("text", new TypeReference("String"), false),
            new("count", new TypeReference("Int32"), false),
            new("due", new TypeReference("DateTime"), false)), []);

        Assert.True(result.IsValid);
        Assert.Equal(["count", "due", "text"], result.NormalizedInputs.Keys.Order(StringComparer.Ordinal));
        Assert.All(result.NormalizedInputs.Values, value => Assert.Equal(System.Text.Json.JsonValueKind.Null, value.ValueKind));
    }

    [Fact]
    public void Known_inputs_add_only_declared_defaults_and_leave_other_values_unresolved()
    {
        var validator = new WorkflowExecutableInputValidator(Registry(("String", typeof(string)), ("Int32", typeof(int))));
        var result = validator.ValidateKnownInputs(Contract(
            new("required", new TypeReference("Int32"), true),
            new("text", new TypeReference("String"), false),
            new("defaulted", new TypeReference("Int32"), false, Json("7"))), []);

        Assert.True(result.IsValid);
        Assert.Equal(7, Assert.Single(result.NormalizedInputs).Value.GetInt32());
    }

    [Fact]
    public void Requiredness_precedes_declared_defaults()
    {
        var validator = new WorkflowExecutableInputValidator(Registry(("Int32", typeof(int))));
        var result = validator.Validate(Contract(new WorkflowDeclaredInput("count", new TypeReference("Int32"), true, Json("9"))), []);

        Assert.False(result.IsValid);
        Assert.Equal(WorkflowExecutableInputValidationReasonCodes.MissingRequired, Assert.Single(result.Findings).ReasonCode);
    }
}
