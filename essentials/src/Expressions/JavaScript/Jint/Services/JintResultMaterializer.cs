using System.Text;
using System.Text.Json;
using Elsa.Expressions.JavaScript.Jint.Options;
using Jint;
using Jint.Native;

namespace Elsa.Expressions.JavaScript.Jint.Services;

/// <summary>Converts a closed-world Jint result to persistable JSON without CLR object materialization.</summary>
internal static class JintResultMaterializer
{
    private const string StringifySlot = "__elsaCanonicalJsonStringify";

    /// <summary>
    /// Captures the engine's intrinsic JSON serializer before user code can replace the mutable
    /// <c>JSON.stringify</c> property. The private slot is non-writable and non-configurable so result
    /// validation always observes the actual returned value.
    /// </summary>
    public static void Initialize(Engine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        var stringify = engine.GetValue("JSON").AsObject().Get("stringify");
        engine.Global.DefineOwnProperty(
            StringifySlot,
            new global::Jint.Runtime.Descriptors.PropertyDescriptor(
                stringify,
                writable: false,
                enumerable: false,
                configurable: false));
    }

    /// <summary>
    /// Serializes <paramref name="value"/> with the engine's intrinsic <c>JSON.stringify</c>, captured before user code
    /// ran, optionally with a <paramref name="replacer"/>. Returns <see langword="null"/> when the value has no JSON form.
    /// </summary>
    public static string? Stringify(Engine engine, JsValue value, JsValue? replacer = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        var serialized = engine.Invoke(
            engine.GetValue(StringifySlot),
            JsValue.Undefined,
            [value, BinaryGuard(engine, replacer)]);
        return serialized.IsString() ? serialized.AsString() : null;
    }

    /// <summary>
    /// A replacer that fails on binary data before it is serialized (spec 1247 FR-008): a typed array would otherwise
    /// become an object keyed by index. It runs the caller's own <paramref name="inner"/> replacer after the check. Only the
    /// engine's own serialization uses it; a script's <c>JSON.stringify</c> is untouched. Plain data is serialized by
    /// <see cref="PlainJson"/> and never gets here; it gives up on a typed array, as on any value it cannot prove plain, so
    /// every byte array reaches this check.
    /// </summary>
    private static JsValue BinaryGuard(Engine engine, JsValue? inner) =>
        new global::Jint.Runtime.Interop.ClrFunction(engine, "binaryGuard", (holder, arguments) =>
        {
            var key = arguments.Length > 0 ? arguments[0] : JsValue.Undefined;
            var value = arguments.Length > 1 ? arguments[1] : JsValue.Undefined;
            JavaScriptByteFunctions.ThrowIfBinary(engine, value);
            return inner is null || inner.IsUndefined() ? value : engine.Invoke(inner, holder, [key, value]);
        });

    /// <summary>
    /// Parses result JSON and checks it against the configured result limits. With <paramref name="projectFiles"/> the byte
    /// limit counts the result as a script produced it: a stored file's content, which the bridge put back and the script
    /// never held, is not counted (spec 1247 D3).
    /// </summary>
    public static JsonElement ParseResult(string json, FeatureOptions options, bool intermediate = false, bool projectFiles = false, long fileContentBytes = 0)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(options);
        ValidatePositive(options.MaxResultBytes, nameof(options.MaxResultBytes));
        ValidatePositive(options.MaxResultDepth, nameof(options.MaxResultDepth));
        ValidatePositive(options.MaxResultNodes, nameof(options.MaxResultNodes));

        // With files projected, the raw text may also carry the content of the files the evaluation entered, once each.
        if (!intermediate && Encoding.UTF8.GetByteCount(json) > options.MaxResultBytes + (projectFiles ? fileContentBytes : 0))
            throw ResultTooLarge(options);

        JsonDocument document;
        try
        {
            // Interim bridge markers need one level of headroom; byte/node limits apply to the normalized result.
            var depth = intermediate ? DepthWithHeadroom(options.MaxResultDepth) : options.MaxResultDepth;
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = depth });
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                $"A JavaScript result exceeds the configured JSON depth limit of {options.MaxResultDepth}.",
                exception);
        }

        using (document)
        {
            if (!intermediate && projectFiles && ProjectedByteCount(document.RootElement) > options.MaxResultBytes)
                throw ResultTooLarge(options);
            if (!intermediate)
                ValidateTree(document.RootElement, options, depth: 1, nodeCount: 0);

            return document.RootElement.Clone();
        }
    }

    private static InvalidOperationException ResultTooLarge(FeatureOptions options) =>
        new($"A JavaScript result exceeds the configured limit of {options.MaxResultBytes} bytes.");

    private static long ProjectedByteCount(JsonElement element)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, SkipValidation = true }))
            StoredFiles.WriteProjected(element, writer);
        return buffer.WrittenCount;
    }

    internal static int DepthWithHeadroom(int depth) => depth < int.MaxValue ? depth + 1 : depth;

    private static int ValidateTree(JsonElement element, FeatureOptions options, int depth, int nodeCount)
    {
        if (depth > options.MaxResultDepth)
        {
            throw new InvalidOperationException(
                $"A JavaScript result exceeds the configured JSON depth limit of {options.MaxResultDepth}.");
        }

        nodeCount++;
        if (nodeCount > options.MaxResultNodes)
        {
            throw new InvalidOperationException(
                $"A JavaScript result exceeds the configured limit of {options.MaxResultNodes} nodes.");
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                    nodeCount = ValidateTree(property.Value, options, depth + 1, nodeCount);
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    nodeCount = ValidateTree(item, options, depth + 1, nodeCount);
                break;
        }

        return nodeCount;
    }

    private static void ValidatePositive(int value, string name)
    {
        if (value <= 0)
            throw new InvalidOperationException($"JavaScript sandbox option '{name}' must be greater than zero.");
    }
}
