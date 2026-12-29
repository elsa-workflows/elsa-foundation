namespace Elsa.Activities.Design.Api.Contracts;

/// <summary>
/// Resolves the shell feature that provides an activity class, so authoring clients can tell where the activity comes from.
/// </summary>
/// <remarks>
/// The class's assembly is matched against the shell's runtime feature catalog. The result is <c>null</c> when the shell
/// has no feature catalog or no feature's startup type lives in that assembly.
/// </remarks>
public interface IActivityFeatureAttributionResolver
{
    /// <summary>
    /// Returns the shell feature id that provides <paramref name="activityType"/>, or <c>null</c>
    /// when the attribution cannot be established.
    /// </summary>
    ValueTask<string?> ResolveProvidingFeatureAsync(Type activityType, CancellationToken cancellationToken);
}
