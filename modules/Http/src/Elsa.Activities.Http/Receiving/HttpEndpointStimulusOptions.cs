using System.Globalization;
using Elsa.Http.Core.Routing;

namespace Elsa.Activities.Http.Receiving;

/// <summary>
/// The non-identity endpoint options an <see cref="HttpEndpoint"/> stamps onto its trigger-binding metadata:
/// authorization flag/policy, per-request timeout, and per-request body size limit. These
/// ride the binding metadata for the middleware to read, but they never participate in
/// <see cref="HttpEndpointStimulus.Hash"/> — two endpoints that differ only in options share a routing key.
/// </summary>
/// <remarks>
/// <see cref="ToMetadata"/> (write) and <see cref="FromMetadata"/> (read) are paired here as the single owner of
/// the wire encoding, so the describe side and the middleware read side cannot drift (#592 item 14). Enforcement
/// defaults are omitted from the metadata to keep bindings lean: <c>Authorize == false</c>, a null <c>Policy</c>, a
/// null <c>RequestTimeout</c>, and a null <c>RequestSizeLimit</c> each contribute no key. The response mode is always
/// stamped so new publications preserve their selected value; absent response-mode metadata still reads as Async for
/// compatibility with existing persisted triggers and bookmarks. Thus <c>FromMetadata(ToMetadata()) == this</c>
/// round-trips.
/// </remarks>
internal sealed record HttpEndpointStimulusOptions(
    bool Authorize = false,
    string? Policy = null,
    TimeSpan? RequestTimeout = null,
    long? RequestSizeLimit = null,
    ResponseMode ResponseMode = ResponseMode.Async,
    HttpEndpointUploadLimits? Upload = null)
{
    /// <summary>The upload limits (spec 1247), never null.</summary>
    public HttpEndpointUploadLimits UploadLimits => Upload ?? HttpEndpointUploadLimits.None;

    internal HttpEndpointProtection? Protection => HttpEndpointProtection.Of(Authorize, Policy);

    /// <summary>An options value with every option at its compatibility default.</summary>
    public static readonly HttpEndpointStimulusOptions None = new();

    /// <summary>
    /// Projects the non-default options to their invariant metadata encoding: <c>authorize</c> as
    /// <c>"true"</c> (omitted when false), <c>policy</c> as the raw string, <c>requestTimeout</c> as an invariant
    /// <c>TimeSpan</c> <c>"c"</c> string (e.g. <c>00:00:30</c>), <c>requestSizeLimit</c> as an invariant
    /// <c>long</c> string, and <c>responseMode</c> as its enum member name. Response mode is always emitted so new
    /// publications record their selected behavior explicitly.
    /// </summary>
    public IReadOnlyDictionary<string, string> ToMetadata()
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);

        if (Authorize)
            metadata[HttpEndpointRouting.AuthorizeMetadataKey] = "true";

        if (!string.IsNullOrWhiteSpace(Policy))
            metadata[HttpEndpointRouting.PolicyMetadataKey] = Policy;

        if (RequestTimeout is { } timeout)
            metadata[HttpEndpointRouting.RequestTimeoutMetadataKey] = timeout.ToString("c", CultureInfo.InvariantCulture);

        if (RequestSizeLimit is { } sizeLimit)
            metadata[HttpEndpointRouting.RequestSizeLimitMetadataKey] = sizeLimit.ToString(CultureInfo.InvariantCulture);

        metadata[HttpEndpointRouting.ResponseModeMetadataKey] = ResponseMode.ToString();
        UploadLimits.WriteTo(metadata);

        return metadata;
    }

    /// <summary>
    /// Reads the options back from claimant-binding metadata, inverting <see cref="ToMetadata"/> (the middleware
    /// read side, #592 item 14). A null or empty metadata dictionary — and any absent, blank, or malformed key —
    /// yields the corresponding default, so <c>FromMetadata(ToMetadata())</c> is the identity on any well-formed
    /// options value.
    /// </summary>
    public static HttpEndpointStimulusOptions FromMetadata(IReadOnlyDictionary<string, string>? metadata)
    {
        if (metadata is null)
            return None;

        return new HttpEndpointStimulusOptions(
            Authorize: metadata.TryGetValue(HttpEndpointRouting.AuthorizeMetadataKey, out var authorize)
                && bool.TryParse(authorize, out var parsedAuthorize) && parsedAuthorize,
            Policy: metadata.GetValueOrDefault(HttpEndpointRouting.PolicyMetadataKey),
            RequestTimeout: metadata.TryGetValue(HttpEndpointRouting.RequestTimeoutMetadataKey, out var timeout)
                && TimeSpan.TryParseExact(timeout, "c", CultureInfo.InvariantCulture, out var parsedTimeout)
                    ? parsedTimeout
                    : null,
            RequestSizeLimit: metadata.TryGetValue(HttpEndpointRouting.RequestSizeLimitMetadataKey, out var sizeLimit)
                && long.TryParse(sizeLimit, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedSizeLimit)
                    ? parsedSizeLimit
                    : null,
            // Absent or unparseable ⇒ Async (the legacy metadata default): an endpoint published before response modes, or a garbled key,
            // preserves today's async/202 contract rather than silently opting into a live write.
            // Enum.TryParse accepts bare numeric strings (e.g. "99") as undefined values, so IsDefined guards them.
            ResponseMode: metadata.TryGetValue(HttpEndpointRouting.ResponseModeMetadataKey, out var responseMode)
                && Enum.TryParse<ResponseMode>(responseMode, ignoreCase: false, out var parsedResponseMode)
                && Enum.IsDefined(parsedResponseMode)
                    ? parsedResponseMode
                    : ResponseMode.Async,
            Upload: HttpEndpointUploadLimits.ReadFrom(metadata) is { IsNone: false } upload ? upload : null);
    }
}
