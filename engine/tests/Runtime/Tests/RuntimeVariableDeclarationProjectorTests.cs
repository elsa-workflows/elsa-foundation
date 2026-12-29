using System.Text.Json;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Values;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class RuntimeVariableDeclarationProjectorTests
{
    private readonly RuntimeVariableDeclarationProjector _projector = new();

    [Fact]
    public void Declarations_are_keyed_by_reference_key_and_defaults_by_name()
    {
        RuntimeVariableDeclaration[] declared = [Declaration("var-counter", "Counter", 7)];

        var declarations = _projector.ProjectDeclarations(declared);
        var defaults = _projector.ProjectDeclaredVariableDefaultsByName(declared);

        Assert.Equal("Counter", declarations["var-counter"].Name);
        Assert.Equal(7, Assert.IsType<JsonElement>(defaults["Counter"]).GetInt32());
    }

    [Fact]
    public void A_null_default_is_kept_as_null()
    {
        Assert.Null(Assert.Single(_projector.ProjectDeclaredVariableDefaultsByName([Declaration("var-value", "Value", null)])).Value);
    }

    private static RuntimeVariableDeclaration Declaration(string key, string name, object? value)
    {
        var type = new ValueTypeDescriptor("Int32");
        var policy = ValueProtectionPolicy.InstanceInline;
        var envelope = value is null
            ? ValueEnvelope.Null(type, policy)
            : ValueEnvelope.Inline(type, JsonSerializer.SerializeToElement(value), policy);
        return new RuntimeVariableDeclaration(
            key,
            name,
            type,
            policy,
            new RuntimeInputBinding(key, type, policy, RuntimeInputBindingSource.Literal, literal: envelope));
    }
}
