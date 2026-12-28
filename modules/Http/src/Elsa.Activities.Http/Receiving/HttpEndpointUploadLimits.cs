using System.Globalization;
using System.Text.Json;
using Elsa.Http.Core.Routing;
using Elsa.Primitives.Models;

namespace Elsa.Activities.Http.Receiving;

/// <summary>
/// The upload limits an <see cref="HttpEndpoint"/> fixes at publish (spec 1247 D5): a per-file size limit and the
/// allowed extensions, blocked extensions and allowed MIME types. Like the request size limit they ride the binding
/// metadata and are checked before dispatch, so a rejected upload never starts or resumes a workflow.
/// </summary>
/// <param name="FileSizeLimit">The largest file allowed, in bytes; null for no limit.</param>
/// <param name="AllowedFileExtensions">Only these extensions (with the dot, any case) are allowed; empty allows all.</param>
/// <param name="BlockedFileExtensions">These extensions (with the dot, any case) are refused; empty refuses none.</param>
/// <param name="AllowedMimeTypes">Only these content types (any case) are allowed; empty allows all.</param>
internal sealed record HttpEndpointUploadLimits(
    long? FileSizeLimit,
    IReadOnlyList<string> AllowedFileExtensions,
    IReadOnlyList<string> BlockedFileExtensions,
    IReadOnlyList<string> AllowedMimeTypes)
{
    /// <summary>No limits.</summary>
    public static readonly HttpEndpointUploadLimits None = new(null, [], [], []);

    /// <summary>Builds limits from authored inputs, dropping blank entries.</summary>
    public static HttpEndpointUploadLimits From(
        long? fileSizeLimit,
        IEnumerable<string>? allowedFileExtensions,
        IEnumerable<string>? blockedFileExtensions,
        IEnumerable<string>? allowedMimeTypes) =>
        new(fileSizeLimit, Clean(allowedFileExtensions), Clean(blockedFileExtensions), Clean(allowedMimeTypes));

    /// <summary>Whether no limit is set.</summary>
    public bool IsNone =>
        FileSizeLimit is null && AllowedFileExtensions.Count == 0 && BlockedFileExtensions.Count == 0 && AllowedMimeTypes.Count == 0;

    /// <summary>
    /// Checks <paramref name="files"/> in Elsa 3's order (size, allowed extensions, blocked extensions, MIME types) and
    /// returns the first rejection with Elsa 3's status code and message, or null when every file passes.
    /// </summary>
    public HttpEndpointUploadRejection? Check(IReadOnlyList<WorkflowFile> files)
    {
        if (files.Count == 0)
            return null;

        if (FileSizeLimit is { } limit && files.Any(file => file.Length > limit))
            return new(413, $"The maximum file size allowed is {limit.ToString(CultureInfo.InvariantCulture)} bytes.");

        if (AllowedFileExtensions.Count > 0 &&
            !files.All(file => AllowedFileExtensions.Contains(Extension(file.FileName), StringComparer.OrdinalIgnoreCase)))
            return new(415, $"Only the following file extensions are allowed: {string.Join(", ", AllowedFileExtensions)}");

        if (BlockedFileExtensions.Count > 0 &&
            files.Any(file => BlockedFileExtensions.Contains(Extension(file.FileName), StringComparer.OrdinalIgnoreCase)))
            return new(415, $"The following file extensions are not allowed: {string.Join(", ", BlockedFileExtensions)}");

        if (AllowedMimeTypes.Count > 0 &&
            !files.All(file => AllowedMimeTypes.Contains(file.ContentType, StringComparer.OrdinalIgnoreCase)))
            return new(415, $"Only the following MIME types are allowed: {string.Join(", ", AllowedMimeTypes)}");

        return null;
    }

    /// <summary>Writes the set limits into binding metadata; unset limits contribute no key.</summary>
    public void WriteTo(IDictionary<string, string> metadata)
    {
        if (FileSizeLimit is { } limit)
            metadata[HttpEndpointRouting.FileSizeLimitMetadataKey] = limit.ToString(CultureInfo.InvariantCulture);
        WriteList(metadata, HttpEndpointRouting.AllowedFileExtensionsMetadataKey, AllowedFileExtensions);
        WriteList(metadata, HttpEndpointRouting.BlockedFileExtensionsMetadataKey, BlockedFileExtensions);
        WriteList(metadata, HttpEndpointRouting.AllowedMimeTypesMetadataKey, AllowedMimeTypes);
    }

    /// <summary>Reads limits back from binding metadata; an absent or malformed key reads as unset.</summary>
    public static HttpEndpointUploadLimits ReadFrom(IReadOnlyDictionary<string, string> metadata) =>
        new(
            metadata.TryGetValue(HttpEndpointRouting.FileSizeLimitMetadataKey, out var limit) &&
            long.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : null,
            ReadList(metadata, HttpEndpointRouting.AllowedFileExtensionsMetadataKey),
            ReadList(metadata, HttpEndpointRouting.BlockedFileExtensionsMetadataKey),
            ReadList(metadata, HttpEndpointRouting.AllowedMimeTypesMetadataKey));

    /// <inheritdoc />
    public bool Equals(HttpEndpointUploadLimits? other) =>
        other is not null &&
        FileSizeLimit == other.FileSizeLimit &&
        AllowedFileExtensions.SequenceEqual(other.AllowedFileExtensions, StringComparer.Ordinal) &&
        BlockedFileExtensions.SequenceEqual(other.BlockedFileExtensions, StringComparer.Ordinal) &&
        AllowedMimeTypes.SequenceEqual(other.AllowedMimeTypes, StringComparer.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(FileSizeLimit, AllowedFileExtensions.Count, BlockedFileExtensions.Count, AllowedMimeTypes.Count);

    // Windows drops trailing dots and spaces when it saves a file, so "evil.exe." and "evil.exe " are ".exe".
    private static string Extension(string fileName) => Path.GetExtension(fileName.TrimEnd('.', ' '));

    private static IReadOnlyList<string> Clean(IEnumerable<string>? values) =>
        values?.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim()).ToArray() ?? [];

    private static void WriteList(IDictionary<string, string> metadata, string key, IReadOnlyList<string> values)
    {
        if (values.Count > 0)
            metadata[key] = JsonSerializer.Serialize(values);
    }

    private static IReadOnlyList<string> ReadList(IReadOnlyDictionary<string, string> metadata, string key)
    {
        if (!metadata.TryGetValue(key, out var json) || string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return Clean(JsonSerializer.Deserialize<string[]>(json));
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

/// <summary>An upload the endpoint refuses before dispatch: the status code and Elsa 3's message.</summary>
internal sealed record HttpEndpointUploadRejection(int StatusCode, string Message);
