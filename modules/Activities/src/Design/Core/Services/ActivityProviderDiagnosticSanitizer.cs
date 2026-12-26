using System.Text.RegularExpressions;
using Elsa.Activities.Design.Core.Models;
using Elsa.Primitives.Diagnostics;

namespace Elsa.Activities.Design.Core.Services;

/// <summary>
/// Converts provider-owned findings into the public, non-disclosing diagnostic subset. Provider code is an
/// extension boundary: arbitrary messages, subjects, paths, remediation, and metadata are not trusted as safe.
/// Recognized codes may use explicitly declared, static public guidance. Runtime diagnostic text is never forwarded.
/// </summary>
public static partial class ActivityProviderDiagnosticSanitizer
{
    private const string FallbackCode = ActivityErrorCodes.ProviderDiagnostic;

    // Keep the two-parameter CLR entry point: callers compiled against the preview packages that carried only this
    // shape (4.0.23-preview) bind to it directly, while optional parameters alone are not binary-compatible.
    public static IReadOnlyList<ActivityDiagnostic> Sanitize(
        IEnumerable<ActivityDiagnostic>? diagnostics,
        string providerKey) =>
        Sanitize(diagnostics, providerKey, null);

    public static IReadOnlyList<ActivityDiagnostic> Sanitize(
        IEnumerable<ActivityDiagnostic>? diagnostics,
        string providerKey,
        IReadOnlyList<ActivityProviderDiagnosticDescriptor>? descriptors = null)
    {
        // Duplicate/invalid declarations never select an arbitrary public explanation. Bound both the
        // contribution and its strings, and do not use any of the runtime diagnostic's free-form fields.
        var guidance = (descriptors ?? []).Take(128)
            .Where(IsValidDescriptor)
            .GroupBy(x => x.Code, StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
        return ActivityDiagnosticOrderer.Order((diagnostics ?? []).Select(x => Sanitize(x, providerKey, guidance)));
    }

    private static ActivityDiagnostic Sanitize(ActivityDiagnostic diagnostic, string providerKey,
        IReadOnlyDictionary<string, ActivityProviderDiagnosticDescriptor> guidance)
    {
        var code = diagnostic.Code is { } candidateCode && DiagnosticCodePattern().IsMatch(candidateCode)
            ? candidateCode
            : FallbackCode;
        var safeProviderKey = providerKey is { } candidateProviderKey && ProviderKeyPattern().IsMatch(candidateProviderKey)
            ? candidateProviderKey
            : "activity-provider";
        guidance.TryGetValue(code, out var descriptor);

        return new(
            code,
            diagnostic.Severity,
            descriptor?.Message ?? "The activity provider reported an issue.",
            new("ActivityDefinition", safeProviderKey),
            new(ProviderKey: safeProviderKey, JsonPointer: PublicPointer(diagnostic.Location?.JsonPointer, descriptor)),
            descriptor?.Remediation ?? "Ask an administrator to review the diagnostic details and activity provider logs.",
            descriptor?.ActionLabel is { } action
                ? new Dictionary<string, string>(StringComparer.Ordinal) { ["actionLabel"] = action }
                : new Dictionary<string, string>(StringComparer.Ordinal));
    }

    private static string? PublicPointer(string? pointer, ActivityProviderDiagnosticDescriptor? descriptor)
    {
        if (descriptor?.JsonPointerPattern is not { } pattern || pointer is null || pointer.Length > 256)
            return descriptor?.JsonPointer;
        var segments = pointer.Split('/');
        var declared = pattern.Split('/');
        if (declared[^1] == "{path}" && segments.Length >= declared.Length &&
            segments.Skip(declared.Length - 1).All(segment => IndexPattern().IsMatch(segment) || PointerSegmentPattern().IsMatch(segment)))
        {
            declared = declared[..^1];
            segments = segments[..declared.Length];
        }
        if (segments.Length != declared.Length) return descriptor.JsonPointer;
        for (var index = 0; index < segments.Length; index++)
        {
            if (declared[index] == "{index}")
            {
                if (!IndexPattern().IsMatch(segments[index])) return descriptor.JsonPointer;
            }
            else if (!StringComparer.Ordinal.Equals(declared[index], segments[index])) return descriptor.JsonPointer;
        }
        return pointer;
    }

    private static bool IsValidPointerPattern(string? pattern) => pattern is null ||
        pattern.Length <= 256 && pattern.StartsWith('/') &&
        pattern.Split('/').Count(segment => segment is "{index}" or "{path}") == 1 && !pattern.Contains("{path}/") &&
        pattern.Split('/').Skip(1).All(segment => segment is "{index}" or "{path}" || PointerSegmentPattern().IsMatch(segment));

    [GeneratedRegex("^(0|[1-9][0-9]{0,3})$", RegexOptions.CultureInvariant)]
    private static partial Regex IndexPattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex PointerSegmentPattern();

    private static bool IsValidDescriptor(ActivityProviderDiagnosticDescriptor descriptor) =>
        descriptor is not null && IsValidPointerPattern(descriptor.JsonPointerPattern) && descriptor.Code is { } code && DiagnosticCodePattern().IsMatch(code) &&
        !string.IsNullOrWhiteSpace(descriptor.Message) && descriptor.Message.Length <= 512 &&
        !string.IsNullOrWhiteSpace(descriptor.Remediation) && descriptor.Remediation.Length <= 512 &&
        (descriptor.JsonPointer is null || descriptor.JsonPointer.Length <= 256 &&
            descriptor.JsonPointer.StartsWith('/') && !descriptor.JsonPointer.Any(char.IsControl)) &&
        (descriptor.ActionLabel is null || !string.IsNullOrWhiteSpace(descriptor.ActionLabel) && descriptor.ActionLabel.Length <= 80);

    [GeneratedRegex("^[a-z0-9][a-z0-9._:-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex DiagnosticCodePattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._:-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex ProviderKeyPattern();
}
