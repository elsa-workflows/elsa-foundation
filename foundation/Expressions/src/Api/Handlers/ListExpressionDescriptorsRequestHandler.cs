using Elsa.Expressions.Api.Models;
using Elsa.Expressions.Api.Requests;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Mediator.Core.Contracts;

namespace Elsa.Expressions.Api.Handlers;

internal sealed class ListExpressionDescriptorsRequestHandler(IExpressionDescriptorRegistry registry)
    : IRequestHandler<ListExpressionDescriptors, ExpressionDescriptorsResponse>
{
    private static readonly ExpressionDescriptorView[] IntrinsicAuthoringDescriptors =
    [
        new("Literal", "Literal", null, ExpressionEditingModeView.Literal),
        new("Object", "Object", null, ExpressionEditingModeView.Structured),
        new("Input", "Input", null, ExpressionEditingModeView.Reference)
    ];

    public Task<ExpressionDescriptorsResponse> Handle(ListExpressionDescriptors request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var descriptors = IntrinsicAuthoringDescriptors
            .Concat(registry.ListAll().Select(descriptor => new ExpressionDescriptorView(
                descriptor.TypeName,
                descriptor.DisplayName,
                ReadText(descriptor, "Description"),
                ToView(descriptor.EditingMode),
                ReadText(descriptor, "ShortName"))))
            .DistinctBy(descriptor => descriptor.Type, StringComparer.Ordinal)
            .OrderBy(descriptor => descriptor.DisplayName, StringComparer.Ordinal)
            .ThenBy(descriptor => descriptor.Type, StringComparer.Ordinal)
            .ToArray();
        return Task.FromResult(new ExpressionDescriptorsResponse(descriptors));
    }

    private static string? ReadText(IExpressionDescriptor descriptor, string property) =>
        descriptor.Properties.TryGetValue(property, out var value) ? value as string : null;

    private static ExpressionEditingModeView ToView(ExpressionEditingMode mode) => mode switch
    {
        ExpressionEditingMode.Literal => ExpressionEditingModeView.Literal,
        ExpressionEditingMode.Text => ExpressionEditingModeView.Text,
        ExpressionEditingMode.Structured => ExpressionEditingModeView.Structured,
        ExpressionEditingMode.Reference => ExpressionEditingModeView.Reference,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported expression editing mode.")
    };
}
