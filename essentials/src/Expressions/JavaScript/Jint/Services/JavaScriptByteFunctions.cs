using System.Text;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Expressions.JavaScript.Jint.Contracts;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Elsa.Expressions.JavaScript.Jint.Services;

/// <summary>
/// The built-ins that work on bytes (spec 1247 D3): <c>fileToBytes</c> and Elsa 3's <c>bytesToString</c>,
/// <c>bytesFromString</c>, <c>bytesToBase64</c> and <c>bytesFromBase64</c>. They are installed directly on the engine,
/// not as host function declarations, because their values are real <c>Uint8Array</c>s, which do not cross as JSON. Byte
/// arrays live only inside a script: <see cref="ThrowIfBinary"/> stops one from leaving it.
/// </summary>
internal static class JavaScriptByteFunctions
{
    /// <summary>The message a byte array leaving a script fails with (spec 1247 FR-008).</summary>
    public const string LeavingScriptMessage =
        "Binary data cannot leave a script: workflow values are JSON. Convert it first with bytesToBase64(bytes) or bytesToString(bytes).";

    /// <summary>
    /// Installs the functions as non-writable globals of <paramref name="engine"/>. <c>fileToBytes</c> reads a file's
    /// stored bytes from <paramref name="values"/>: a script sees a file without its content (spec 1247 D3).
    /// </summary>
    public static void Install(Engine engine, IScriptValueEvaluation values)
    {
        Define(engine, JavaScriptBuiltInFunctions.FileToBytes, (_, arguments) => FileToBytes(engine, values, arguments));
        Define(engine, JavaScriptBuiltInFunctions.BytesToString, (_, arguments) =>
            new JsString(Encoding.UTF8.GetString(Bytes(engine, JavaScriptBuiltInFunctions.BytesToString, arguments))));
        Define(engine, JavaScriptBuiltInFunctions.BytesFromString, (_, arguments) =>
            NewBytes(engine, Encoding.UTF8.GetBytes(Text(engine, JavaScriptBuiltInFunctions.BytesFromString, arguments))));
        Define(engine, JavaScriptBuiltInFunctions.BytesToBase64, (_, arguments) =>
            new JsString(Convert.ToBase64String(Bytes(engine, JavaScriptBuiltInFunctions.BytesToBase64, arguments))));
        Define(engine, JavaScriptBuiltInFunctions.BytesFromBase64, (_, arguments) => FromBase64(engine, arguments));
    }

    /// <summary>
    /// Fails when <paramref name="value"/> is binary data (a typed array, an <c>ArrayBuffer</c> or a <c>DataView</c>):
    /// workflow values are JSON, so bytes must be converted before they leave the script.
    /// </summary>
    public static void ThrowIfBinary(Engine engine, JsValue value)
    {
        if (IsBinary(value))
            throw new JavaScriptException(engine.Intrinsics.TypeError, LeavingScriptMessage);
    }

    private static bool IsBinary(JsValue value) =>
        value is JsTypedArray or JsArrayBuffer ||
        // Jint's DataView type is internal.
        value is ObjectInstance instance && instance.GetType().Name == "JsDataView";

    private static JsValue FileToBytes(Engine engine, IScriptValueEvaluation values, JsValue[] arguments)
    {
        const string name = JavaScriptBuiltInFunctions.FileToBytes;
        // Only a file the script read has bytes: a script cannot create one (spec 1247 D3).
        if (arguments.Length == 0 || !values.TryGetFileContent(arguments[0], out var content))
            throw new JavaScriptException(engine.Intrinsics.TypeError,
                $"{name}: the argument is not a file the script read. Pass a File value, for example an HTTP Endpoint's Files item.");

        try
        {
            return NewBytes(engine, Convert.FromBase64String(content));
        }
        catch (FormatException)
        {
            throw new JavaScriptException(engine.Intrinsics.TypeError, $"{name}: the file's content is not valid Base64.");
        }
    }

    private static JsValue FromBase64(Engine engine, JsValue[] arguments)
    {
        const string name = JavaScriptBuiltInFunctions.BytesFromBase64;
        try
        {
            return NewBytes(engine, Convert.FromBase64String(Text(engine, name, arguments)));
        }
        catch (FormatException)
        {
            throw new JavaScriptException(engine.Intrinsics.Error, $"{name}: the text is not valid Base64.");
        }
    }

    private static JsValue NewBytes(Engine engine, byte[] bytes)
    {
        var array = (JsTypedArray)engine.Intrinsics.Uint8Array.Construct([JsNumber.Create(bytes.Length)], engine.Intrinsics.Uint8Array);
        for (var index = 0; index < bytes.Length; index++)
            array[index] = JsNumber.Create(bytes[index]);
        return array;
    }

    private static byte[] Bytes(Engine engine, string name, JsValue[] arguments)
    {
        var value = arguments.Length > 0 ? arguments[0] : JsValue.Undefined;
        switch (value)
        {
            case JsTypedArray typed:
            {
                var bytes = new byte[typed.Length];
                for (var index = 0; index < bytes.Length; index++)
                    bytes[index] = ToByte(engine, name, typed[index]);
                return bytes;
            }
            case JsArray array:
            {
                // Grown as the elements are read, never from the declared length: a sparse array's length costs the script
                // nothing, so a hole fails at once instead of after a host allocation of that size.
                var bytes = new List<byte>();
                for (uint index = 0; index < array.Length; index++)
                    bytes.Add(ToByte(engine, name, array.Get(index)));
                return bytes.ToArray();
            }
            default:
                throw new JavaScriptException(engine.Intrinsics.TypeError,
                    $"{name}: the argument is not bytes. Pass a Uint8Array, for example from fileToBytes, or an array of integers 0–255.");
        }
    }

    private static byte ToByte(Engine engine, string name, JsValue value)
    {
        if (value.IsNumber())
        {
            var number = value.AsNumber();
            if (number is >= 0 and <= 255 && Math.Floor(number) == number)
                return (byte)number;
        }

        throw new JavaScriptException(engine.Intrinsics.TypeError, $"{name}: every byte must be an integer 0–255.");
    }

    private static string Text(Engine engine, string name, JsValue[] arguments) =>
        arguments.Length > 0 && arguments[0].IsString()
            ? arguments[0].AsString()
            : throw new JavaScriptException(engine.Intrinsics.TypeError, $"{name}: the argument is not a string.");

    // Configurable, as the other built-ins: a script's own top-level declaration of the name hides it (spec 1223 FR-027).
    private static void Define(Engine engine, string name, Func<JsValue, JsValue[], JsValue> implementation) =>
        engine.Global.DefineOwnProperty(name, new PropertyDescriptor(
            new ClrFunction(engine, name, implementation), writable: false, enumerable: false, configurable: true));
}
