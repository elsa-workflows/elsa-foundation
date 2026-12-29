using Microsoft.AspNetCore.Routing.Template;

namespace Elsa.Http.Routing;

/// <summary>
/// Orders route templates so that the most specific one comes first, as ASP.NET does: per segment a literal comes
/// before a parameter and a parameter before a catch-all, then the shorter template comes first. Without it,
/// <c>orders/{id}</c> could take a request for <c>orders/list</c>.
/// </summary>
internal static class RouteTemplateSpecificity
{
    public static IComparer<RouteTemplate> Comparer { get; } = Comparer<RouteTemplate>.Create(Compare);

    private static int Compare(RouteTemplate left, RouteTemplate right)
    {
        foreach (var (leftSegment, rightSegment) in left.Segments.Zip(right.Segments))
            if (Rank(leftSegment).CompareTo(Rank(rightSegment)) is var order and not 0)
                return order;

        return left.Segments.Count != right.Segments.Count
            ? left.Segments.Count.CompareTo(right.Segments.Count)
            : StringComparer.Ordinal.Compare(left.TemplateText, right.TemplateText);
    }

    // A segment that mixes text and a parameter, such as file.{ext}, counts as a parameter.
    private static int Rank(TemplateSegment segment) =>
        segment.Parts.Any(part => part.IsCatchAll) ? 2 : segment.Parts.Any(part => part.IsParameter) ? 1 : 0;
}
