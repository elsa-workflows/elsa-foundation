using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Services;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class NullPolicyDefaultsTests
{
    [Theory]
    [InlineData("Int32")]
    [InlineData("Boolean")]
    [InlineData("DateTime")]
    [InlineData("Guid")]
    public void A_null_for_a_target_that_accepts_null_is_kept_under_either_policy(string alias)
    {
        // An authored member accepts null whatever its type (ADR 0045 section 2), so callers pass acceptsNull: true for it.
        var value = ValueEnvelope.Null(new ValueTypeDescriptor(alias), ValueProtectionPolicy.InstanceInline);
        foreach (var policies in new[] { WorkflowValuePolicies.Off, new WorkflowValuePolicies(DefaultOnNull: true) })
            Assert.Equal(ValuePresence.ExplicitNull, NullPolicyDefaults.NormalizeNull(value, acceptsNull: true, policies, "Variable 'Example'").Presence);
    }

    [Fact]
    public void A_null_for_a_non_nullable_target_is_refused_or_takes_the_type_default_under_default_on_null()
    {
        var value = ValueEnvelope.Null(new ValueTypeDescriptor("Int32"), ValueProtectionPolicy.InstanceInline);
        var refusal = Assert.ThrowsAny<InvalidOperationException>(() =>
            NullPolicyDefaults.NormalizeNull(value, acceptsNull: false, WorkflowValuePolicies.Off, "Input 'Example'"));
        Assert.StartsWith("VF-ACT-004", refusal.Message);
        var substituted = NullPolicyDefaults.NormalizeNull(value, acceptsNull: false,
            new WorkflowValuePolicies(DefaultOnNull: true), "Input 'Example'");
        Assert.Equal(0, substituted.InlineValue!.Value.GetInt32());
        // A date has no type default, so default-on-null cannot rescue it.
        Assert.ThrowsAny<InvalidOperationException>(() => NullPolicyDefaults.NormalizeNull(
            ValueEnvelope.Null(new ValueTypeDescriptor("DateTime"), ValueProtectionPolicy.InstanceInline), acceptsNull: false,
            new WorkflowValuePolicies(DefaultOnNull: true), "Input 'Example'"));
    }

    private enum TestChoice { First = 1 }

    [Theory]
    [InlineData(typeof(bool))]
    [InlineData(typeof(byte))]
    [InlineData(typeof(sbyte))]
    [InlineData(typeof(short))]
    [InlineData(typeof(ushort))]
    [InlineData(typeof(int))]
    [InlineData(typeof(uint))]
    [InlineData(typeof(long))]
    [InlineData(typeof(ulong))]
    [InlineData(typeof(float))]
    [InlineData(typeof(double))]
    [InlineData(typeof(decimal))]
    [InlineData(typeof(TestChoice))]
    public void Supported_scalar_defaults_preserve_the_declared_CLR_type(Type type)
    {
        Assert.True(NullPolicyDefaults.TryGetTypeDefault(type, out var value));
        Assert.NotNull(value);
        Assert.Equal(type, value.GetType());
        Assert.Equal(Activator.CreateInstance(type), value);
    }

    [Theory]
    [InlineData(typeof(DateTime))]
    [InlineData(typeof(DateTimeOffset))]
    [InlineData(typeof(DateOnly))]
    [InlineData(typeof(TimeOnly))]
    [InlineData(typeof(TimeSpan))]
    [InlineData(typeof(Guid))]
    [InlineData(typeof(string))]
    [InlineData(typeof(object))]
    [InlineData(typeof(int[]))]
    [InlineData(typeof(int?))]
    public void Other_types_have_no_fabricated_default(Type type)
    {
        Assert.False(NullPolicyDefaults.TryGetTypeDefault(type, out var value));
        Assert.Null(value);
    }

    [Theory]
    [InlineData("Boolean", false)]
    [InlineData("Int32", 0)]
    [InlineData("Int64", 0L)]
    [InlineData("Double", 0d)]
    public void Authored_aliases_have_the_same_defaults(string alias, object expected)
    {
        Assert.True(NullPolicyDefaults.TryGetTypeDefault(alias, out var value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("String")]
    [InlineData("Any")]
    [InlineData("DateTime")]
    [InlineData("TimeSpan")]
    [InlineData("Guid")]
    public void Other_authored_aliases_have_no_fabricated_default(string alias) =>
        Assert.False(NullPolicyDefaults.TryGetTypeDefault(alias, out _));
}
