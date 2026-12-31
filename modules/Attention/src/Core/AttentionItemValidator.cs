namespace Elsa.Attention.Core;

internal static class AttentionItemValidator
{
    public static void Validate(AttentionItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Generation))
            throw new ArgumentException("Attention item identity and generation are required.");
        if (string.IsNullOrWhiteSpace(item.Title) || item.Count < 1)
            throw new ArgumentException("Attention item title and a positive count are required.");
        if (item.LastObservedAt < item.OccurredAt)
            throw new ArgumentException("Attention item observation time cannot precede occurrence time.");
        if (string.IsNullOrWhiteSpace(item.Destination.Path) || !item.Destination.Path.StartsWith('/'))
            throw new ArgumentException("Attention item destinations must use host-relative paths.");
        if (string.IsNullOrWhiteSpace(item.Destination.Label))
            throw new ArgumentException("Attention item destination label is required.");
        if (item.Correlations.Any(x => string.IsNullOrWhiteSpace(x.Kind) || string.IsNullOrWhiteSpace(x.Value)))
            throw new ArgumentException("Attention correlations require a kind and value.");
    }
}
