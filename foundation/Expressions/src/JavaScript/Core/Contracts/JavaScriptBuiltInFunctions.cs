namespace Elsa.Expressions.JavaScript.Core.Contracts;

/// <summary>
/// The names of the built-in .NET-implemented functions of every JavaScript surface (spec 1223 FR-006, FR-007, FR-026)
/// and the read roots, which the function naming rule reserves (FR-027, ADR 0045 §5 D-5). The engine registers the
/// implementations; publish and the analyzers use the names. There is no <c>toJson</c>: scripts serialize with
/// <c>JSON.stringify</c> (FR-009).
/// </summary>
public static class JavaScriptBuiltInFunctions
{
    public const string NewGuid = "newGuid";
    public const string NewGuidString = "newGuidString";
    public const string GetGuidString = "getGuidString";
    public const string NewShortGuid = "newShortGuid";
    public const string GetShortGuid = "getShortGuid";
    public const string ParseGuid = "parseGuid";
    public const string StringToBase64 = "stringToBase64";
    public const string StringFromBase64 = "stringFromBase64";

    /// <summary>
    /// <c>deepClone(value)</c>: an independent deep copy of a JSON value, so a script can change the copy without
    /// changing the variable it read (issue #6215). Jint has no <c>structuredClone</c>.
    /// </summary>
    public const string DeepClone = "deepClone";

    /// <summary>
    /// <c>fileToBytes(file)</c>: a File value's bytes as a <c>Uint8Array</c> (spec 1247 D3). Scripts read a file's bytes
    /// only through it, so a later storage profile changes no script.
    /// </summary>
    public const string FileToBytes = "fileToBytes";

    /// <summary><c>bytesToString(bytes)</c>: UTF-8 decode, as Elsa 3 (spec 1247 D3).</summary>
    public const string BytesToString = "bytesToString";

    /// <summary><c>bytesFromString(text)</c>: UTF-8 encode to a <c>Uint8Array</c>, as Elsa 3 (spec 1247 D3).</summary>
    public const string BytesFromString = "bytesFromString";

    /// <summary><c>bytesToBase64(bytes)</c>: standard Base64, as Elsa 3 (spec 1247 D3).</summary>
    public const string BytesToBase64 = "bytesToBase64";

    /// <summary><c>bytesFromBase64(text)</c>: standard Base64 decode to a <c>Uint8Array</c>, as Elsa 3 (spec 1247 D3).</summary>
    public const string BytesFromBase64 = "bytesFromBase64";

    /// <summary>
    /// The built-ins that work on bytes. They exchange <c>Uint8Array</c>s, which are not JSON, so the engine installs
    /// them itself rather than as host function declarations; a byte array cannot leave a script.
    /// </summary>
    public static IReadOnlyList<string> ByteFunctionNames { get; } = [FileToBytes, BytesToString, BytesFromString, BytesToBase64, BytesFromBase64];

    /// <summary>The read roots a script reads engine-owned values through (ADR 0089, ADR 0045 §5 D-5).</summary>
    public static IReadOnlyList<string> ReadRoots { get; } = ["variables", "input", "activities", "workflow", "args"];

    /// <summary>The built-in function names.</summary>
    public static IReadOnlySet<string> Names { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        NewGuid, NewGuidString, GetGuidString, NewShortGuid, GetShortGuid, ParseGuid, StringToBase64, StringFromBase64,
        DeepClone, FileToBytes, BytesToString, BytesFromString, BytesToBase64, BytesFromBase64,
    };
}
