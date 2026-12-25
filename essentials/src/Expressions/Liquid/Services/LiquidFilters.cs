using System.Text;
using System.Text.Json.Nodes;
using Fluid;
using Fluid.Ast;
using Fluid.Filters;
using Fluid.Values;

namespace Elsa.Expressions.Liquid.Services;

/// <summary>The filters a template may use: Fluid's own without the time filters, and <c>base64</c> and <c>keys</c>.</summary>
/// <remarks>
/// Fluid passes a value on unchanged when it does not know a filter, so a misspelled one would give a wrong result
/// without an error. That is why a template is checked against <see cref="Names"/> before it renders.
/// </remarks>
internal static class LiquidFilters
{
    // They read the host's clock or time zone, which the binding-readonly-v1 profile does not offer.
    private static readonly HashSet<string> TimeFilters = new(StringComparer.Ordinal) { "date", "format_date", "time_zone" };

    public static IReadOnlySet<string> Names { get; } = Register(new TemplateOptions()).Filters
        .Select(filter => filter.Key)
        .Where(name => !TimeFilters.Contains(name))
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>Adds the filters Fluid does not have.</summary>
    public static TemplateOptions Register(TemplateOptions options)
    {
        options.Filters.AddFilter("base64", ToBase64);
        options.Filters.AddFilter("keys", GetKeys);
        return options;
    }

    /// <summary>One message for each filter in the template that can't be used.</summary>
    public static IReadOnlyCollection<string> Validate(IFluidTemplate template)
    {
        var visitor = new FilterVisitor();
        visitor.VisitTemplate(template);
        return visitor.Used.Where(name => !Names.Contains(name))
            .Select(name => TimeFilters.Contains(name)
                ? $"The Liquid filter '{name}' needs a clock or a time zone, which the binding-readonly-v1 capability profile does not offer."
                : $"There is no Liquid filter '{name}'.")
            .ToArray();
    }

    private static async ValueTask<FluidValue> ToBase64(FluidValue input, FilterArguments arguments, TemplateContext context)
    {
        if (input.IsNil())
            return input;

        // A list or an object is encoded as JSON, any other value as it renders. A JSON text, number or Boolean is an Object to Fluid too.
        var hasStructure = input.Type is FluidValues.Array or FluidValues.Dictionary or FluidValues.Object && input.ToObjectValue() is not JsonValue;
        var text = hasStructure
            ? await MiscFilters.Json(input, FilterArguments.Empty, context)
            : input;
        return new StringValue(Convert.ToBase64String(Encoding.UTF8.GetBytes(text.ToStringValue())));
    }

    private static ValueTask<FluidValue> GetKeys(FluidValue input, FilterArguments arguments, TemplateContext context) =>
        input.ToObjectValue() is IFluidIndexable dictionary
            ? new ArrayValue(dictionary.Keys.Select(key => (FluidValue)new StringValue(key)).ToArray())
            : throw new InvalidOperationException("The Liquid filter 'keys' needs an object.");

    private sealed class FilterVisitor : AstVisitor
    {
        public SortedSet<string> Used { get; } = new(StringComparer.Ordinal);

        protected override Expression VisitFilterExpression(FilterExpression filterExpression)
        {
            Used.Add(filterExpression.Name);
            return base.VisitFilterExpression(filterExpression);
        }
    }
}
