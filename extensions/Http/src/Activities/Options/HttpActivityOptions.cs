namespace Elsa.Activities.Http.Options;

/// <summary>
/// Redirect limits of the named client <see cref="Constants.HttpActivityConstants.HttpClientName"/>, which connector
/// activities send through. Default-constructable, so hosts can override it via
/// <c>services.Configure&lt;HttpActivityOptions&gt;(...)</c>.
/// </summary>
public record HttpActivityOptions
{
    /// <summary>Whether the client follows redirects automatically. Defaults to <c>true</c>.</summary>
    public bool AllowAutoRedirect { get; init; } = true;

    /// <summary>Maximum number of automatic redirects to follow (bounds redirect loops). Defaults to 8.</summary>
    public int MaxAutomaticRedirections { get; init; } = 8;
}
