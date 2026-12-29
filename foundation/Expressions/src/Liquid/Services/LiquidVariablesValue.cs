using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Liquid.Helpers;
using Fluid;
using Fluid.Values;

namespace Elsa.Expressions.Liquid.Services;

/// <summary>
/// The Liquid <c>variables</c> root (spec 1222 FR-005): <c>{{ variables.order }}</c> reads the value publish pinned for
/// <c>order</c>; on a template with a computed read (<c>{{ variables[key] }}</c>) any other name goes through the host's
/// recorded lookup. A computed name that matches nothing renders nil (FR-011); an unset declared variable is JSON
/// <c>null</c>, which Liquid also renders as nil. A refused read fails the render, and the host has recorded it.
/// For filters the root is a dictionary of every name the template can read.
/// </summary>
internal sealed class LiquidVariablesValue(
    IReadOnlyDictionary<string, JsonElement> pinned,
    IExpressionVariableReader? reader,
    TemplateOptions options) : FluidValue, IFluidIndexable
{
    private readonly Dictionary<string, FluidValue> _values = new(StringComparer.Ordinal);

    public override FluidValues Type => FluidValues.Dictionary;

    public IEnumerable<string> Keys => pinned.Keys.Concat(reader?.CandidateNames ?? []).Distinct(StringComparer.Ordinal);

    public int Count => Keys.Count();

    public bool TryGetValue(string name, out FluidValue value)
    {
        value = Read(name);
        return true;
    }

    public override ValueTask<FluidValue> GetValueAsync(string name, TemplateContext context) =>
        ValueTask.FromResult(Read(name));

    public override ValueTask<FluidValue> GetIndexAsync(FluidValue index, TemplateContext context) =>
        ValueTask.FromResult(Read(index.ToStringValue()));

    /// <summary>
    /// <c>{% for v in variables %}</c> enumerates every name the template can read, as <c>[name, value]</c> pairs like a
    /// Liquid hash; each value is read through the same recorded lookup (FR-008).
    /// </summary>
    public override IEnumerable<FluidValue> Enumerate(TemplateContext context)
    {
        foreach (var name in Keys.ToArray())
            yield return new ArrayValue([new StringValue(name), Read(name)]);
    }

    private FluidValue Read(string name)
    {
        if (_values.TryGetValue(name, out var known))
            return known;

        FluidValue value;
        if (pinned.TryGetValue(name, out var element))
            value = Create(element);
        else if (reader is null)
            value = NilValue.Instance;
        else
        {
            var read = reader.Read(name);
            value = read.Outcome switch
            {
                ExpressionVariableReadOutcome.Present => Create(read.Value),
                ExpressionVariableReadOutcome.Refused => throw new InvalidOperationException(read.Refusal),
                _ => NilValue.Instance
            };
        }

        _values[name] = value;
        return value;
    }

    private FluidValue Create(JsonElement element) =>
        element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            ? NilValue.Instance
            : FluidValue.Create(DynamicValueMaterializer.Materialize(element), options);

    public override bool Equals(FluidValue other) => ReferenceEquals(this, other);

    public override bool ToBooleanValue() => true;

    public override decimal ToNumberValue() => 0;

    public override string ToStringValue() => "";

    public override object ToObjectValue() => this;

    public override void WriteTo(TextWriter writer, TextEncoder encoder, CultureInfo cultureInfo)
    {
    }

    public override bool Equals(object? obj) => ReferenceEquals(this, obj);

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}
