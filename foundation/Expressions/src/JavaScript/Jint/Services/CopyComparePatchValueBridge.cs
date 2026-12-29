using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using Elsa.Expressions.JavaScript.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Jint.Contracts;
using Elsa.Expressions.JavaScript.Jint.Options;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;
using Microsoft.Extensions.Options;

namespace Elsa.Expressions.JavaScript.Jint.Services;

/// <summary>
/// The default script value bridge: copy, compare, patch (spec 1228 research R-1). Each value read enters as a plain,
/// changeable JavaScript value built from its JSON; the JSON is kept, with the numbers a double cannot hold exactly.
/// After the run each value is compared with what entered, JavaScript with JavaScript (ADR 0090 C2): numbers compare as
/// doubles and object members in any order. An unchanged value is never written, and an unchanged value that is written
/// elsewhere (returned, or placed inside another value) is written from its original JSON. A changed object reports a
/// member change whose untouched members keep their stored text; a changed array is written whole.
/// </summary>
internal sealed class CopyComparePatchValueBridge(IOptions<FeatureOptions> options) : IScriptValueBridge
{
    public IScriptValueEvaluation Begin(Engine engine)
        => Begin(engine, undefinedAsNull: false);

    public IScriptValueEvaluation Begin(Engine engine, bool undefinedAsNull)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return new Evaluation(engine, options.Value, undefinedAsNull);
    }

    private sealed class Evaluation : IScriptValueEvaluation
    {
        private const char MarkerStart = '';
        private readonly Engine _engine;
        private readonly JsValue _proxyConstructor;
        private readonly JsValue _objectCreate;
        private readonly Dictionary<ObjectInstance, ObjectInstance> _holeSafeArrays = new(ReferenceEqualityComparer.Instance);
        private readonly FeatureOptions _options;
        private readonly bool _undefinedAsNull;
        private readonly List<ExecutionWarning> _warnings = [];
        public IReadOnlyList<ExecutionWarning> Warnings => _warnings;
        private readonly Dictionary<ObjectInstance, JsonElement> _origins = new(ReferenceEqualityComparer.Instance);
        // Spec 1247 D3: the stored JSON of each file the evaluation entered, content included; the script holds the file
        // without its content. A value holding a file is compared with its projection (every file without content), kept
        // apart from the origin it is written from, so an unchanged file compares equal and still leaves with its bytes.
        private readonly Dictionary<ObjectInstance, JsonElement> _files = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<ObjectInstance, JsonElement> _comparisons = new(ReferenceEqualityComparer.Instance);
        // Where each file a value holds was entered: a value is unchanged only while every slot still holds that very file,
        // since the projection cannot tell two files with the same visible members apart.
        private readonly Dictionary<ObjectInstance, List<(JsValue[] Path, ObjectInstance File)>> _fileSlots = new(ReferenceEqualityComparer.Instance);
        // The markers standing for a changed file: their members are as the script holds them, still carrying undefined and
        // infinity markers, so they are written member by member (FileMarker).
        private readonly HashSet<string> _fileMarkers = new(StringComparer.Ordinal);
        // The changed file FileMarker is serializing: its own members are marked, but it is not marked again.
        private ObjectInstance? _fileInProgress;
        private readonly Dictionary<ObjectInstance, string> _originPaths = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, string> _markerPaths = new(StringComparer.Ordinal);
        private readonly List<JavaScriptLossyNumber> _exact = [];
        private readonly Dictionary<ObjectInstance, bool> _unchanged = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
        private readonly List<JavaScriptLossyNumber> _lossy = [];
        private readonly Dictionary<double, JavaScriptLossyNumber> _lossyByValue = [];
        private readonly string _markerPrefix = MarkerStart + Guid.NewGuid().ToString("N") + ":";
        private JsValue? _replacer;
        private JsValue? _infinityReplacer;
        private long _enterTicks;
        private long _collectTicks;
        private long _bytes;
        private bool _disposed;

        public Evaluation(Engine engine, FeatureOptions options, bool undefinedAsNull)
        {
            _engine = engine;
            _proxyConstructor = engine.GetValue("Proxy");
            _objectCreate = engine.Intrinsics.Object.Get("create");
            _options = options;
            _undefinedAsNull = undefinedAsNull;
        }

        public IReadOnlyList<JavaScriptLossyNumber> LossyNumbers => _lossy;

        public JsValue Enter(string key, JsonElement value)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            var started = Stopwatch.GetTimestamp();
            try
            {
                var entered = Create(value, key);
                _entries[key] = new Entry(value, entered);
                _bytes += JsonMarshal.GetRawUtf8Value(value).Length;
                return entered;
            }
            finally
            {
                _enterTicks += Stopwatch.GetTimestamp() - started;
            }
        }

        public ScriptValueChange Collect(string key, JsValue current, bool assigned)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            var started = Stopwatch.GetTimestamp();
            try
            {
                if (assigned)
                {
                    var whole = WriteCore(current, key);
                    return new ScriptValueChange(key, ScriptValueChangeKind.WholeAssignment, whole.Value, [key], whole.Losses);
                }

                // A value never read, or a primitive (which only an assignment can change), is unchanged.
                if (!_entries.TryGetValue(key, out var entry) || current is not ObjectInstance instance || IsUnchanged(instance))
                    return ScriptValueChange.Unchanged(key);

                if (entry.Element.ValueKind != JsonValueKind.Object || !current.IsObject() || current.IsArray())
                {
                    // FR-004: a changed array is written as a whole.
                    var array = WriteCore(current, key);
                    return new ScriptValueChange(key, ScriptValueChangeKind.WholeAssignment, array.Value, [key], array.Losses);
                }

                var marked = Mark(current);
                var changed = new List<string>();
                var losses = new List<JavaScriptPrecisionLoss>();
                var buffer = new ArrayBufferWriter<byte>();
                // Plain .NET over JSON: no script code runs here, so its memory is not the script's.
                JsonElement patched;
                try
                {
                    using (EvaluationLimits.ExcludeHostWork(_engine))
                    {
                        using (var writer = NewWriter(buffer))
                        {
                            Patch(entry.Element, marked.Root, key, writer, changed, losses, marked.Markers);
                        }

                        patched = JintResultMaterializer.ParseResult(System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan), _options, projectFiles: true, fileContentBytes: _fileContentBytes);
                    }
                }
                finally
                {
                    Forget(marked.Markers);
                }

                _bytes += buffer.WrittenCount;
                return new ScriptValueChange(key, ScriptValueChangeKind.MemberChange, patched, changed, losses);
            }
            finally
            {
                _collectTicks += Stopwatch.GetTimestamp() - started;
            }
        }

        public ScriptValueChange Preview(string key, JsValue current, bool assigned)
        {
            // Collect itself, remembering nothing: a later change by the script, or the real Collect, judges afresh.
            // Restored, not cleared: a toJSON met while previewing can call a host function that previews again.
            var outer = _previewing;
            _previewing = true;
            try
            {
                return Collect(key, current, assigned);
            }
            finally
            {
                _previewing = outer;
            }
        }

        private bool _previewing;
        private int _markerCount;

        // Lossy numbers written from their original JSON; a preview writes nothing, so it records none.
        private void WroteExactly(string path)
        {
            if (!_previewing)
                _exact.AddRange(_lossy.Where(number => IsWithin(number.Path, path)));
        }

        public ScriptValueWrite Write(JsValue value, string path)
        {
            ArgumentException.ThrowIfNullOrEmpty(path);
            var started = Stopwatch.GetTimestamp();
            try
            {
                return WriteCore(value, path);
            }
            finally
            {
                _collectTicks += Stopwatch.GetTimestamp() - started;
            }
        }

        public bool TryFindLoss(double value, out JavaScriptLossyNumber? number) => _lossyByValue.TryGetValue(value, out number);

        public bool TryGetFileContent(JsValue value, out string content)
        {
            content = string.Empty;
            if (value is not ObjectInstance instance || !_files.TryGetValue(instance, out var stored))
                return false;
            content = stored.GetProperty(FileContentMember).GetString()!;
            return true;
        }

        public IReadOnlyCollection<JavaScriptLossyNumber> WrittenExactly => _exact;

        private static bool IsWithin(string path, string prefix) =>
            path == prefix ||
            (path.StartsWith(prefix, StringComparison.Ordinal) && path.Length > prefix.Length && path[prefix.Length] is '.' or '[');

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            JavaScriptValueBridgeMetrics.Record(
                Stopwatch.GetElapsedTime(0, _enterTicks),
                Stopwatch.GetElapsedTime(0, _collectTicks),
                _bytes);
        }

        private ScriptValueWrite WriteCore(JsValue value, string path)
        {
            if (value.IsUndefined())
                return new ScriptValueWrite(null, []);

            var marked = Mark(value);
            if (IsUndefinedMarker(marked.Root))
            {
                Forget(marked.Markers);
                return new ScriptValueWrite(null, []);
            }
            var losses = new List<JavaScriptPrecisionLoss>();
            var buffer = new ArrayBufferWriter<byte>();
            // Plain .NET over JSON: no script code runs here, so its memory is not the script's.
            JsonElement json;
            try
            {
                using (EvaluationLimits.ExcludeHostWork(_engine))
                {
                    using (var writer = NewWriter(buffer))
                    {
                        WriteMarked(marked.Root, path, arrayPath: null, writer, losses, marked.Markers);
                    }

                    // The serialized value is returned as is only when nothing in it was replaced: no marker, no loss and
                    // no Infinity, which is written as null even when no lossy entered number has its sign.
                    json = JintResultMaterializer.ParseResult(System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan), _options, projectFiles: true, fileContentBytes: _fileContentBytes);
                }
            }
            finally
            {
                Forget(marked.Markers);
            }

            _bytes += buffer.WrittenCount;
            return new ScriptValueWrite(json, losses);
        }

        /// <summary>
        /// Serializes a value, replacing each unchanged entered object or array met on the way down by a marker string
        /// that names its original JSON. The markers carry a per-evaluation nonce, so script data cannot forge one.
        /// </summary>
        private (JsonElement Root, Dictionary<string, JsonElement> Markers) Mark(JsValue value)
        {
            var markers = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            // A value with no object in it (a number, a string) cannot hold an entered value: no replacer is needed, unless
            // an entered number became Infinity, which JSON writes as null and so must be marked to be found.
            // Restored, not cleared: a toJSON can call a host function whose variable read previews another value.
            var outer = _currentMarkers;
            _currentMarkers = markers;
            try
            {
                var text = Serialize(value, infinity: true, markers)
                    ?? throw new InvalidOperationException("A JavaScript result must be representable as persistable JSON.");
                using (EvaluationLimits.ExcludeHostWork(_engine))
                {
                    return (JintResultMaterializer.ParseResult(text, _options, intermediate: true), markers);
                }
            }
            catch
            {
                Forget(markers);
                throw;
            }
            finally
            {
                _currentMarkers = outer;
            }
        }

        /// <summary>
        /// <c>JSON.stringify</c> of a script value, marking infinite numbers and, given <paramref name="markers"/>, each
        /// unchanged entered object. Plain data is serialized in .NET (<see cref="PlainJson"/>), which runs no script code:
        /// host work, not counted against the script. Anything else goes through the engine's <c>JSON.stringify</c>, which
        /// can run the script's toJSON, getters or Proxy traps: counted, even inside host work.
        /// </summary>
        private string? Serialize(JsValue value, bool infinity, Dictionary<string, JsonElement>? markers)
        {
            // Inside a .NET serialization, comparing a nested value that is not plain would run the script's code in the
            // middle of it: instead the whole serialization gives up before any script code runs, and the engine does it
            // all, in its own order.
            var outerPlainOnly = _plainOnly;
            bool serialized;
            string? plain;
            try
            {
                _plainOnly = true;
                using (EvaluationLimits.ExcludeHostWork(_engine))
                    serialized = PlainJson.TryStringify(_engine, value, infinity ? InfinityMarkerText : null, markers is null ? null : MarkerFor, out plain,
                        infinity ? () => UndefinedMarkerText : null);
            }
            catch (NotPlainInside) when (!outerPlainOnly)
            {
                serialized = false;
                plain = null;
            }
            finally
            {
                _plainOnly = outerPlainOnly;
            }

            if (serialized)
                return plain;
            if (outerPlainOnly)
                throw NotPlainInside.Instance;

            // Markers taken before the serializer gave up are not in any text: start again.
            if (markers is not null)
            {
                Forget(markers);
                markers.Clear();
            }

            using (EvaluationLimits.CountScriptWork(_engine))
            {
                if (markers is not null)
                    return JintResultMaterializer.Stringify(_engine, value, _replacer ??= NewReplacer());
                return infinity
                    ? JintResultMaterializer.Stringify(_engine, value, InfinityOnlyReplacer())
                    : JintResultMaterializer.Stringify(_engine, value);
            }
        }

        // Whether a .NET serialization is running, which must not run the script's code.
        private bool _plainOnly;

        // Thrown up to the outermost .NET serialization when a value inside it is not plain.
        private sealed class NotPlainInside : Exception
        {
            public static readonly NotPlainInside Instance = new();
        }

        // A Mark's markers, once written: their origin paths are needed no longer, and every preview makes new ones.
        private void Forget(Dictionary<string, JsonElement> markers)
        {
            foreach (var marker in markers.Keys)
            {
                _markerPaths.Remove(marker);
                _fileMarkers.Remove(marker);
            }
        }

        // The marker standing for an unchanged entered object, or null to serialize it. A file the script read always gets
        // one, so it leaves with its stored content (spec 1247 D3).
        private string? MarkerFor(ObjectInstance instance)
        {
            if (_currentMarkers is null || ReferenceEquals(instance, _fileInProgress) || !_origins.TryGetValue(instance, out var origin))
                return null;
            if (!IsUnchanged(instance))
                return _files.TryGetValue(instance, out var stored) ? FileMarker(instance, stored) : null;
            // Numbered across the evaluation, not per Mark: a nested Mark (a toJSON calling a host function that reads
            // a variable) must not reuse a marker whose origin path the outer Mark still needs.
            var marker = _markerPrefix + (_markerCount++).ToString(CultureInfo.InvariantCulture);
            _currentMarkers[marker] = origin;
            _markerPaths[marker] = _originPaths[instance];
            return marker;
        }

        private Dictionary<string, JsonElement>? _currentMarkers;

        /// <summary>
        /// A changed file the script read: its members as the script holds them, with its stored content put back. A script
        /// never sees the content, so setting it is refused.
        /// </summary>
        private string FileMarker(ObjectInstance instance, JsonElement stored)
        {
            if (instance.GetOwnProperty(FileContentMember) != PropertyDescriptor.Undefined)
                throw new JavaScriptException(_engine.Intrinsics.TypeError,
                    "A script cannot set a file's content. Read its bytes with fileToBytes(file); files come from activity outputs.");

            // Serialized with the current markers, so an entered value the script placed inside the file (another file
            // included) is still written from its stored JSON.
            // Into markers of its own, merged afterwards: a serialization that falls back to the engine clears the markers it
            // was given, which must not be the outer serialization's.
            var outer = _fileInProgress;
            var outerMarkers = _currentMarkers!;
            var own = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            _fileInProgress = instance;
            _currentMarkers = own;
            string text;
            try
            {
                text = Serialize(instance, infinity: true, markers: own)
                    ?? throw new InvalidOperationException("A JavaScript result must be representable as persistable JSON.");
            }
            finally
            {
                _fileInProgress = outer;
                _currentMarkers = outerMarkers;
            }

            foreach (var (key, value) in own)
                outerMarkers[key] = value;

            JsonElement written;
            using (EvaluationLimits.ExcludeHostWork(_engine))
            {
                using var current = JsonDocument.Parse(text);
                // A changed file must still be a file, or its bytes would leave as plain JSON a later script could read.
                if (!KeepsFileShape(current.RootElement))
                    throw new JavaScriptException(_engine.Intrinsics.TypeError,
                        "A script can change a file's name, fileName, contentType and length, but not add or remove members or clear them: " +
                        "name, fileName and contentType stay text and length a number. Copy what you need into a new object instead.");
                var buffer = new ArrayBufferWriter<byte>();
                using (var writer = NewWriter(buffer))
                {
                    writer.WriteStartObject();
                    foreach (var property in current.RootElement.EnumerateObject())
                        property.WriteTo(writer);
                    writer.WritePropertyName(FileContentMember);
                    stored.GetProperty(FileContentMember).WriteTo(writer);
                    writer.WriteEndObject();
                }

                using var document = JsonDocument.Parse(buffer.WrittenMemory);
                written = document.RootElement.Clone();
            }

            var marker = _markerPrefix + (_markerCount++).ToString(CultureInfo.InvariantCulture);
            outerMarkers[marker] = written;
            _fileMarkers.Add(marker);
            return marker;
        }

        // A changed file's members as the script holds them, written as WriteMarked writes an object's: an undefined member
        // dropped (or null), an infinite number null with its loss, and the stored content kept.
        private void WriteChangedFile(
            JsonElement file,
            string path,
            string? arrayPath,
            Utf8JsonWriter writer,
            List<JavaScriptPrecisionLoss> losses,
            IReadOnlyDictionary<string, JsonElement> markers)
        {
            writer.WriteStartObject();
            foreach (var property in file.EnumerateObject())
            {
                if (IsUndefinedMarker(property.Value) && !_undefinedAsNull)
                {
                    Warn("VF-UNDEF-002", ValuePaths.Member(path, property.Name), "An undefined object property was dropped.");
                    continue;
                }

                writer.WritePropertyName(property.Name);
                WriteMarked(property.Value, ValuePaths.Member(path, property.Name), arrayPath, writer, losses, markers);
            }

            writer.WriteEndObject();
        }

        private const string FileContentMember = StoredFiles.ContentMember;

        // The Base64 content of every distinct file the evaluation entered: the bytes a result may carry beyond the result limit,
        // since the script never held them. A file repeated in a result counts against the limit each further time.
        private long _fileContentBytes;
        private readonly HashSet<string> _countedContents = new(StringComparer.Ordinal);

        private long FileBound => _options.MaxResultBytes + _fileContentBytes;

        // Checked while an entered value is written back, so repeating a file cannot grow the output past the bound first.
        private void EnsureWithinFileBound(Utf8JsonWriter writer)
        {
            if (_fileContentBytes > 0 && writer.BytesCommitted + writer.BytesPending > FileBound)
                throw new InvalidOperationException($"A JavaScript result exceeds the configured limit of {_options.MaxResultBytes} bytes.");
        }

        // The value as a script sees it: every stored file in it without its content.
        private static JsonElement Project(JsonElement element)
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = NewWriter(buffer))
                StoredFiles.WriteProjected(element, writer);
            using var document = JsonDocument.Parse(buffer.WrittenMemory);
            return document.RootElement.Clone();
        }

        // A changed file as the script holds it: exactly the four visible members, the texts text (not undefined) and length
        // a finite number. Undefined and non-finite values arrive as marker strings, so they fail these checks.
        private bool KeepsFileShape(JsonElement current)
        {
            if (current.ValueKind != JsonValueKind.Object)
                return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in current.EnumerateObject())
            {
                var fits = property.Name switch
                {
                    "name" or "fileName" or "contentType" => property.Value.ValueKind == JsonValueKind.String && !IsUndefinedMarker(property.Value),
                    "length" => property.Value.ValueKind == JsonValueKind.Number,
                    _ => false
                };
                if (!fits || !seen.Add(property.Name))
                    return false;
            }

            return seen.Count == 4;
        }

        private static bool IsStoredFile(JsonElement element) => StoredFiles.IsStoredFile(element);

        // A script cannot create a file: an object of the stored file shape leaving the script that is not a file it read
        // (a file it read leaves as a marker, never as an object).
        private static void RefuseScriptBuiltFile(JsonElement element)
        {
            if (IsStoredFile(element))
                throw new InvalidOperationException(StoredFiles.ScriptBuiltMessage);
        }

        private JsValue NewReplacer()
        {
            var lookup = new ClrFunction(_engine, "lookup", (_, arguments) =>
            {
                var candidate = arguments.At(0);
                return candidate is ObjectInstance instance && MarkerFor(instance) is { } marker ? new JsString(marker) : candidate;
            });
            var infinity = InfinityMarker();
            // .NET, not JavaScript: nothing the script changed on the prototypes can intercept it, and it runs no script
            // statement, so the bridge's work stays apart from the script's in the evaluation limits.
            return new ClrFunction(_engine, "replacer", (holder, arguments) =>
            {
                var value = UnboxNumber(arguments.At(1));
                if (value.IsUndefined())
                    return new JsString(UndefinedMarkerText);
                if (value.IsNumber() && !double.IsFinite(value.AsNumber()))
                    return infinity.Call(JsValue.Undefined, [value]);
                return ProtectArrayHoles(value is ObjectInstance ? lookup.Call(JsValue.Undefined, [value]) : value);
            });
        }

        /// <summary>
        /// JSON writes <c>Infinity</c> as <c>null</c>. A number that entered as a value too large for a double holds
        /// <c>Infinity</c>, so on the way out it is marked: an unchanged one still compares equal to what entered, and one
        /// that is written is a loss (spec 1228 FR-011: a number that becomes Infinity is lossy).
        /// </summary>
        private ClrFunction InfinityMarker() =>
            new(_engine, "infinity", (_, arguments) => new JsString(InfinityMarkerText(arguments.At(0).AsNumber())));

        private string UndefinedMarkerText => _markerPrefix + "undefined";
        private bool IsUndefinedMarker(JsonElement value) => value.ValueKind == JsonValueKind.String && value.GetString() == UndefinedMarkerText;
        private string InfinityMarkerText(double value) => _markerPrefix + (double.IsNaN(value) ? "nan" : value > 0 ? "+inf" : "-inf");

        private bool TryReadInfinity(JsonElement element, out double value)
        {
            value = 0;
            if (element.ValueKind != JsonValueKind.String)
                return false;
            var text = element.GetString()!;
            if (StringComparer.Ordinal.Equals(text, InfinityMarkerText(double.PositiveInfinity)))
                value = double.PositiveInfinity;
            else if (StringComparer.Ordinal.Equals(text, InfinityMarkerText(double.NegativeInfinity)))
                value = double.NegativeInfinity;
            else if (StringComparer.Ordinal.Equals(text, InfinityMarkerText(double.NaN)))
                value = double.NaN;
            else
                return false;
            return true;
        }

        private JsValue InfinityOnlyReplacer()
        {
            if (_infinityReplacer is not null)
                return _infinityReplacer;
            var infinity = InfinityMarker();
            return _infinityReplacer = new ClrFunction(_engine, "replacer", (holder, arguments) =>
            {
                var value = UnboxNumber(arguments.At(1));
                if (value.IsUndefined())
                    return new JsString(UndefinedMarkerText);
                return value.IsNumber() && !double.IsFinite(value.AsNumber()) ? infinity.Call(JsValue.Undefined, [value]) : ProtectArrayHoles(value);
            });
        }

        // JSON.stringify reads an array index (and that value's toJSON) before calling its replacer. Guard the Get
        // itself so an inherited getter or object never fills a hole. Own getters retain the original receiver and
        // serialization order; cached proxies retain identity so cycles still fail rather than expanding forever.
        private JsValue ProtectArrayHoles(JsValue value)
        {
            if (value is not ObjectInstance array || !array.IsArray()) return value;
            if (_holeSafeArrays.TryGetValue(array, out var known)) return known;
            var handler = _engine.Invoke(_objectCreate, JsValue.Undefined, [JsValue.Null]).AsObject();
            handler.DefineOwnProperty("get", new PropertyDescriptor(new ClrFunction(_engine, "arrayIndex", (_, arguments) =>
            {
                var key = arguments.At(1);
                if (key.IsString() && uint.TryParse(key.AsString(), NumberStyles.None, CultureInfo.InvariantCulture, out var index) &&
                    index != uint.MaxValue && key.AsString() == index.ToString(CultureInfo.InvariantCulture) &&
                    array.GetOwnProperty(key) == PropertyDescriptor.Undefined)
                    return JsValue.Undefined;
                return array.Get(key, array);
            }), writable: false, enumerable: false, configurable: false));
            var guarded = _engine.Construct(_proxyConstructor, [array, handler]).AsObject();
            _holeSafeArrays[array] = guarded;
            _holeSafeArrays[guarded] = guarded;
            return guarded;
        }

        private static JsValue UnboxNumber(JsValue value) =>
            value is IJsPrimitive { Type: Types.Number } ? JsNumber.Create(TypeConverter.ToNumber(value)) : value;

        private bool IsUnchanged(ObjectInstance instance)
        {
            if (_previewing)
                return ComputeUnchanged(instance);
            if (_unchanged.TryGetValue(instance, out var known))
                return known;

            var unchanged = ComputeUnchanged(instance);
            if (_origins.ContainsKey(instance))
                _unchanged[instance] = unchanged;
            return unchanged;
        }

        private bool ComputeUnchanged(ObjectInstance instance)
        {
            if (!_origins.TryGetValue(instance, out var origin))
                return false;
            if (_comparisons.TryGetValue(instance, out var projection))
                origin = projection;

            var text = Serialize(instance, infinity: true, markers: null);
            bool unchanged;
            if (text is null)
                unchanged = false;
            else
            {
                using var hostWork = EvaluationLimits.ExcludeHostWork(_engine);
                using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = JintResultMaterializer.DepthWithHeadroom(Math.Max(_options.MaxResultDepth, _options.MaxInputDepth)) });
                unchanged = SameJavaScriptValue(origin, document.RootElement, null);
            }

            if (unchanged && _files.Count > 0)
                unchanged = FilesStayInTheirSlots(instance);
            return unchanged;
        }

        /// <summary>
        /// Whether the files <paramref name="instance"/> holds now are exactly those entered in it, each in its slot. The
        /// projection cannot tell a file from another with the same visible members, or from plain metadata without bytes,
        /// so a file moved in, out or between slots is a change. It walks what serialization writes: enumerable own data
        /// properties, never into binary data, no script code run. It is iterative, and a value deeper than the result depth
        /// limit (which serializing it would refuse anyway) counts as changed.
        /// </summary>
        private bool FilesStayInTheirSlots(ObjectInstance instance)
        {
            var expected = _fileSlots.TryGetValue(instance, out var slots) ? slots : [];
            var found = new List<(string Path, ObjectInstance File)>();
            var visited = new HashSet<ObjectInstance>(ReferenceEqualityComparer.Instance) { instance };
            var pending = new Stack<(ObjectInstance Value, List<string> Path)>();
            pending.Push((instance, []));
            while (pending.TryPop(out var current))
            {
                // As deep as a value may enter or leave: one that entered is walked in full.
                if (current.Path.Count > Math.Max(_options.MaxResultDepth, _options.MaxInputDepth))
                    return false;
                foreach (var key in current.Value.GetOwnPropertyKeys(Types.String))
                {
                    var descriptor = current.Value.GetOwnProperty(key);
                    if (descriptor == PropertyDescriptor.Undefined || !descriptor.Enumerable || descriptor.IsAccessorDescriptor() ||
                        descriptor.Value is not ObjectInstance child || child is JsTypedArray or JsArrayBuffer)
                        continue;
                    var childPath = new List<string>(current.Path) { key.ToString() };
                    if (_files.ContainsKey(child))
                        found.Add((SlotKey(childPath), child));
                    else if (visited.Add(child))
                        pending.Push((child, childPath));
                }
            }

            if (found.Count != expected.Count)
                return false;
            var byPath = expected.ToDictionary(slot => SlotKey(slot.Path.Select(key => key.ToString())), slot => slot.File, StringComparer.Ordinal);
            return found.All(file => byPath.TryGetValue(file.Path, out var entered) && ReferenceEquals(entered, file.File));
        }

        // A slot's path as a JSON array of its keys: no property name can make two paths collide.
        private static string SlotKey(IEnumerable<string> path) => JsonSerializer.Serialize(path);

        // The file slots of a value Create just built: itself when it is a file, else those recorded for it.
        private IEnumerable<(JsValue[] Path, ObjectInstance File)> SlotsOf(JsValue value)
        {
            if (value is not ObjectInstance instance)
                return [];
            if (_files.ContainsKey(instance))
                return [([], instance)];
            return _fileSlots.TryGetValue(instance, out var slots) ? slots : [];
        }

        private void AddSlots(ref List<(JsValue[] Path, ObjectInstance File)>? slots, JsValue key, JsValue child)
        {
            foreach (var (path, file) in SlotsOf(child))
            {
                slots ??= [];
                slots.Add(([key, .. path], file));
            }
        }

        private JsValue Create(JsonElement element, string path) => Create(element, path, out _);

        // holdsFile: whether the value is or contains a stored file, whose projection it is then compared with.
        private JsValue Create(JsonElement element, string path, out bool holdsFile)
        {
            holdsFile = false;
            switch (element.ValueKind)
            {
                case JsonValueKind.Object when IsStoredFile(element):
                {
                    // Spec 1247 D3: a script sees a file without its bytes.
                    var value = _engine.Intrinsics.Object.Construct(Arguments.Empty);
                    foreach (var property in element.EnumerateObject())
                    {
                        if (property.Name != FileContentMember)
                            value.DefineOwnProperty(property.Name, new PropertyDescriptor(Create(property.Value, ValuePaths.Member(path, property.Name)), writable: true, enumerable: true, configurable: true));
                    }

                    _origins[value] = element;
                    _files[value] = element;
                    // Each distinct file once: the same file entering again (a second getOutput) raises no bound.
                    var content = element.GetProperty(FileContentMember).GetString()!;
                    if (_countedContents.Add(content))
                        _fileContentBytes += content.Length;
                    _comparisons[value] = Project(element);
                    _originPaths[value] = path;
                    holdsFile = true;
                    return value;
                }
                case JsonValueKind.Object:
                {
                    var value = _engine.Intrinsics.Object.Construct(Arguments.Empty);
                    List<(JsValue[] Path, ObjectInstance File)>? slots = null;
                    foreach (var property in element.EnumerateObject())
                    {
                        var member = Create(property.Value, ValuePaths.Member(path, property.Name), out var memberHoldsFile);
                        value.DefineOwnProperty(property.Name, new PropertyDescriptor(member, writable: true, enumerable: true, configurable: true));
                        holdsFile |= memberHoldsFile;
                        if (memberHoldsFile)
                            AddSlots(ref slots, new JsString(property.Name), member);
                    }

                    _origins[value] = element;
                    if (holdsFile)
                    {
                        _comparisons[value] = Project(element);
                        _fileSlots[value] = slots!;
                    }
                    _originPaths[value] = path;
                    return value;
                }
                case JsonValueKind.Array:
                {
                    // Built from its items, as an array literal is (#6221): an array filled index by index through
                    // DefineOwnProperty loses elements in Jint's slice whenever the start is above 0.
                    var items = new JsValue[element.GetArrayLength()];
                    List<(JsValue[] Path, ObjectInstance File)>? slots = null;
                    var index = 0;
                    foreach (var item in element.EnumerateArray())
                    {
                        items[index] = Create(item, ValuePaths.Index(path, index), out var itemHoldsFile);
                        holdsFile |= itemHoldsFile;
                        if (itemHoldsFile)
                            AddSlots(ref slots, new JsString(index.ToString(CultureInfo.InvariantCulture)), items[index]);
                        index++;
                    }

                    var value = new JsArray(_engine, items);
                    _origins[value] = element;
                    if (holdsFile)
                    {
                        _comparisons[value] = Project(element);
                        _fileSlots[value] = slots!;
                    }
                    _originPaths[value] = path;
                    return value;
                }
                case JsonValueKind.String:
                    return new JsString(element.GetString()!);
                case JsonValueKind.Number:
                    return CreateNumber(element.GetRawText(), path);
                case JsonValueKind.True:
                    return JsBoolean.True;
                case JsonValueKind.False:
                    return JsBoolean.False;
                case JsonValueKind.Null:
                    return JsValue.Null;
                default:
                    throw new InvalidOperationException($"JSON kind '{element.ValueKind}' is not a persistable JavaScript parameter value.");
            }
        }

        private JsValue CreateNumber(string text, string path)
        {
            if (!JavaScriptNumberPrecision.IsExact(text, out var held, out var isInteger))
            {
                var lossy = new JavaScriptLossyNumber(path, text, JavaScriptNumberPrecision.JavaScriptText(held), held, isInteger);
                _lossy.Add(lossy);
                _lossyByValue.TryAdd(held, lossy);
            }

            return JsNumber.Create(held);
        }

        /// <summary>Writes a serialized value, putting back the original JSON of each marker and finding the losses.</summary>
        private void WriteMarked(
            JsonElement element,
            string path,
            string? arrayPath,
            Utf8JsonWriter writer,
            List<JavaScriptPrecisionLoss> losses,
            IReadOnlyDictionary<string, JsonElement> markers,
            bool arrayElement = false)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.String when IsUndefinedMarker(element):
                    if (arrayElement)
                        Warn("VF-UNDEF-003", path, "An undefined array element or hole became a null placeholder.");
                    writer.WriteNullValue();
                    break;
                case JsonValueKind.String when TryReadInfinity(element, out var infinity):
                    // JSON has no Infinity: it is written as null, and the number it came from carries that loss.
                    if (_lossyByValue.TryGetValue(infinity, out var lost))
                        losses.Add(new JavaScriptPrecisionLoss(path, lost, "null", arrayPath));
                    else
                        Warn("VF-NUM-001", path, "A computed non-finite number became null.");
                    writer.WriteNullValue();
                    break;
                case JsonValueKind.String when markers.TryGetValue(element.GetString()!, out var origin) && _fileMarkers.Contains(element.GetString()!):
                    WriteChangedFile(origin, path, arrayPath, writer, losses, markers);
                    EnsureWithinFileBound(writer);
                    break;
                case JsonValueKind.String when markers.TryGetValue(element.GetString()!, out var origin):
                    origin.WriteTo(writer);
                    EnsureWithinFileBound(writer);
                    // Written from its original JSON: its lossy numbers keep every digit.
                    if (_markerPaths.TryGetValue(element.GetString()!, out var originPath))
                        WroteExactly(originPath);
                    break;
                case JsonValueKind.Number:
                    var text = element.GetRawText();
                    if (_lossyByValue.TryGetValue(JavaScriptNumberPrecision.Parse(text), out var lossy))
                        losses.Add(new JavaScriptPrecisionLoss(path, lossy, text, arrayPath));
                    element.WriteTo(writer);
                    break;
                case JsonValueKind.Object:
                    RefuseScriptBuiltFile(element);
                    writer.WriteStartObject();
                    foreach (var property in element.EnumerateObject())
                    {
                        if (IsUndefinedMarker(property.Value) && !_undefinedAsNull)
                        {
                            Warn("VF-UNDEF-002", ValuePaths.Member(path, property.Name), "An undefined object property was dropped.");
                            continue;
                        }
                        writer.WritePropertyName(property.Name);
                        WriteMarked(property.Value, ValuePaths.Member(path, property.Name), arrayPath, writer, losses, markers);
                    }

                    writer.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    var index = 0;
                    foreach (var item in element.EnumerateArray())
                        WriteMarked(item, ValuePaths.Index(path, index++), arrayPath ?? path, writer, losses, markers, arrayElement: true);
                    writer.WriteEndArray();
                    break;
                default:
                    element.WriteTo(writer);
                    break;
            }
        }

        private void Warn(string code, string path, string message)
        {
            if (_previewing)
                return;
            var root = ValuePaths.Root(path);
            _warnings.Add(new ExecutionWarning(code, $"{message} Path: {path}.", ExecutionWarningSeverity.Warning)
            {
                ProtectedForm = new ExecutionWarning(code, $"{message} Path: {root}.", ExecutionWarningSeverity.Warning)
            });
        }

        /// <summary>
        /// Writes the stored object with the script's changes patched in: an unchanged member keeps its stored text, a
        /// changed object member is patched in turn, and anything else changed is written as the script holds it.
        /// </summary>
        private void Patch(
            JsonElement original,
            JsonElement current,
            string path,
            Utf8JsonWriter writer,
            List<string> changed,
            List<JavaScriptPrecisionLoss> losses,
            IReadOnlyDictionary<string, JsonElement> markers)
        {
            if (current.ValueKind == JsonValueKind.Object)
                RefuseScriptBuiltFile(current);
            if (SameJavaScriptValue(original, current, markers))
            {
                // Kept as stored: its lossy numbers keep every digit, so they were not read and lost (FR-015).
                original.WriteTo(writer);
                WroteExactly(path);
                return;
            }

            if (original.ValueKind != JsonValueKind.Object || current.ValueKind != JsonValueKind.Object)
            {
                changed.Add(path);
                WriteMarked(current, path, arrayPath: null, writer, losses, markers);
                return;
            }

            var members = Members(current);
            var stored = Members(original);
            writer.WriteStartObject();
            foreach (var (name, value) in stored)
            {
                var memberPath = ValuePaths.Member(path, name);
                if (!members.TryGetValue(name, out var now))
                {
                    changed.Add(memberPath);
                    continue;
                }

                if (IsUndefinedMarker(now) && !_undefinedAsNull)
                {
                    changed.Add(memberPath);
                    Warn("VF-UNDEF-002", memberPath, "An undefined object property was dropped.");
                    continue;
                }

                writer.WritePropertyName(name);
                Patch(value, now, memberPath, writer, changed, losses, markers);
            }

            foreach (var (name, value) in members)
            {
                if (stored.ContainsKey(name))
                    continue;
                var memberPath = ValuePaths.Member(path, name);
                changed.Add(memberPath);
                if (IsUndefinedMarker(value) && !_undefinedAsNull)
                {
                    Warn("VF-UNDEF-002", memberPath, "An undefined object property was dropped.");
                    continue;
                }
                writer.WritePropertyName(name);
                WriteMarked(value, memberPath, arrayPath: null, writer, losses, markers);
            }

            writer.WriteEndObject();
        }

        /// <summary>
        /// Whether two JSON values are the same JavaScript value: numbers equal as doubles, object members equal in any
        /// order, arrays element by element. A marker in <paramref name="current"/> stands for the original it names.
        /// </summary>
        private bool SameJavaScriptValue(JsonElement original, JsonElement current, IReadOnlyDictionary<string, JsonElement>? markers)
        {
            if (markers is not null && current.ValueKind == JsonValueKind.String && markers.TryGetValue(current.GetString()!, out var origin))
                return SameJavaScriptValue(original, origin, null);

            switch (original.ValueKind)
            {
                case JsonValueKind.Number when TryReadInfinity(current, out var infinity):
                    return JavaScriptNumberPrecision.Parse(original.GetRawText()) == infinity;
                case JsonValueKind.Number:
                    return current.ValueKind == JsonValueKind.Number &&
                           JavaScriptNumberPrecision.Parse(original.GetRawText()) == JavaScriptNumberPrecision.Parse(current.GetRawText());
                case JsonValueKind.String:
                    return current.ValueKind == JsonValueKind.String && StringComparer.Ordinal.Equals(original.GetString(), current.GetString());
                case JsonValueKind.Object:
                {
                    if (current.ValueKind != JsonValueKind.Object)
                        return false;
                    var stored = Members(original);
                    var now = Members(current);
                    return stored.Count == now.Count &&
                           stored.All(member => now.TryGetValue(member.Key, out var value) && SameJavaScriptValue(member.Value, value, markers));
                }
                case JsonValueKind.Array:
                {
                    if (current.ValueKind != JsonValueKind.Array || original.GetArrayLength() != current.GetArrayLength())
                        return false;
                    using var left = original.EnumerateArray();
                    using var right = current.EnumerateArray();
                    while (left.MoveNext() && right.MoveNext())
                    {
                        if (!SameJavaScriptValue(left.Current, right.Current, markers))
                            return false;
                    }

                    return true;
                }
                default:
                    return original.ValueKind == current.ValueKind;
            }
        }

        /// <summary>Object members by name; a repeated name keeps its last value, as a JavaScript object does.</summary>
        private static Dictionary<string, JsonElement> Members(JsonElement element)
        {
            var members = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                members.Remove(property.Name);
                members[property.Name] = property.Value;
            }

            return members;
        }

        private static Utf8JsonWriter NewWriter(IBufferWriter<byte> buffer) =>
            new(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, SkipValidation = true });


        private sealed record Entry(JsonElement Element, JsValue Value);
    }
}

/// <summary>Paths of values inside an evaluation, such as <c>variables.order.items[0]</c> or <c>args['a b']</c>.</summary>
internal static class ValuePaths
{
    public static string Member(string path, string name) =>
        IsIdentifier(name) ? $"{path}.{name}" : $"{path}[{JsonSerializer.Serialize(name)}]";

    public static string Index(string path, int index) => $"{path}[{index.ToString(CultureInfo.InvariantCulture)}]";

    /// <summary>
    /// The root a path starts at: <c>variables.order</c> for <c>variables.order.items[0]</c>, <c>args</c> for
    /// <c>args.a</c>. Members below the root can be keys of a stored value, so a value-free diagnostic names roots only.
    /// </summary>
    public static string Root(string path)
    {
        var end = SegmentEnd(path, 0);
        if (!StringComparer.Ordinal.Equals(path[..end], "variables") || end >= path.Length)
            return path[..end];
        return path[..SegmentEnd(path, path[end] == '.' ? end + 1 : end)];
    }

    // The end of the segment starting at `start`: an identifier runs to the next '.' or '['; a bracket runs to its ']',
    // past a quoted name's escapes.
    private static int SegmentEnd(string path, int start)
    {
        if (start < path.Length && path[start] == '[')
        {
            var index = start + 1;
            var quoted = index < path.Length && path[index] == '"';
            for (index += quoted ? 1 : 0; index < path.Length; index++)
            {
                if (quoted && path[index] == '\\')
                    index++;
                else if (quoted && path[index] == '"')
                    quoted = false;
                else if (!quoted && path[index] == ']')
                    return index + 1;
            }

            return path.Length;
        }

        var next = path.IndexOfAny(['.', '['], start);
        return next < 0 ? path.Length : next;
    }

    private static bool IsIdentifier(string name) =>
        name.Length > 0 &&
        (char.IsLetter(name[0]) || name[0] is '_' or '$') &&
        name.All(character => char.IsLetterOrDigit(character) || character is '_' or '$');
}

/// <summary>The bridge's cost per evaluation (spec 1228 FR-010), on the <c>Elsa.Expressions.JavaScript</c> meter.</summary>
internal static class JavaScriptValueBridgeMetrics
{
    public const string MeterName = "Elsa.Expressions.JavaScript";
    public const string EnterDuration = "elsa.javascript.value_bridge.enter.duration";
    public const string CollectDuration = "elsa.javascript.value_bridge.collect.duration";
    public const string BytesConverted = "elsa.javascript.value_bridge.bytes";

    private static readonly Meter Meter = new(MeterName);
    private static readonly Histogram<double> Enter = Meter.CreateHistogram<double>(EnterDuration, "ms", "Time the script value bridge spent converting values into one JavaScript evaluation.");
    private static readonly Histogram<double> Collect = Meter.CreateHistogram<double>(CollectDuration, "ms", "Time the script value bridge spent finding changes and converting values out of one JavaScript evaluation.");
    private static readonly Histogram<long> Bytes = Meter.CreateHistogram<long>(BytesConverted, "By", "JSON bytes the script value bridge converted in and out of one JavaScript evaluation.");

    public static void Record(TimeSpan enter, TimeSpan collect, long bytes)
    {
        Enter.Record(enter.TotalMilliseconds);
        Collect.Record(collect.TotalMilliseconds);
        Bytes.Record(bytes);
    }
}
