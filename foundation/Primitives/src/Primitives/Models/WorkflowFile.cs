using System.Text.Json.Serialization;

namespace Elsa.Primitives.Models;

/// <summary>
/// A file held as a durable workflow value: the <c>File</c> kind (spec 1247 D1). It is plain JSON with its bytes inline
/// as standard Base64, so it is stored, captured and restored like every other value, and nothing about it is live
/// (ADR 0046 V7, <em>Kinds</em>). The member names are the camelCase names of Elsa 3's <c>IFormFile</c> members, so a
/// converted script that reads <c>file.name</c> reads the same value. <see cref="Content"/> is a storage form only: a
/// script sees a file without it and reads the bytes through the <c>fileToBytes</c> built-in (spec 1247 D3, ADR 0046
/// <em>Kinds</em>), so a later storage profile that holds the bytes elsewhere changes no script.
/// </summary>
/// <param name="Name">The form field name the file was posted under.</param>
/// <param name="FileName">The file name the client sent, without any directory part.</param>
/// <param name="ContentType">The media type the client sent; <c>application/octet-stream</c> when it sent none.</param>
/// <param name="Length">The size in bytes.</param>
/// <param name="Content">The bytes, standard Base64.</param>
/// <remarks>
/// Every member is required: an object without <c>content</c> (what a script sees, spec 1247 D3) is no file, so writing one
/// to a <c>File</c> variable fails its type check.
/// </remarks>
public sealed record WorkflowFile(
    [property: JsonRequired] string Name,
    [property: JsonRequired] string FileName,
    [property: JsonRequired] string ContentType,
    [property: JsonRequired] long Length,
    [property: JsonRequired] string Content)
{
    /// <summary>The kind's alias.</summary>
    public const string Alias = "File";

    /// <summary>The content type of a file whose client sent none.</summary>
    public const string DefaultContentType = "application/octet-stream";

    /// <summary>
    /// Creates a file value from received bytes: the directory part of <paramref name="fileName"/> is dropped (with
    /// either separator) and a missing content type becomes <see cref="DefaultContentType"/>.
    /// </summary>
    public static WorkflowFile FromBytes(string? name, string? fileName, string? contentType, ReadOnlySpan<byte> bytes) =>
        new(
            name ?? string.Empty,
            StripDirectory(fileName),
            string.IsNullOrWhiteSpace(contentType) ? DefaultContentType : contentType.Trim(),
            bytes.Length,
            Convert.ToBase64String(bytes));

    /// <summary>The bytes <see cref="Content"/> holds.</summary>
    public byte[] GetBytes() => Convert.FromBase64String(Content);

    private static string StripDirectory(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName))
            return string.Empty;

        var separator = fileName.LastIndexOfAny(['/', '\\']);
        return separator >= 0 ? fileName[(separator + 1)..] : fileName;
    }
}
