using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using ElsaScript;
using Lab;
using Parlot;
using Parlot.Fluent;

// Both Parlot paths use the same grammar. No type checking, publishing, or I/O inside timings.
var stopwatch = Stopwatch.StartNew();
var fluent = Fluent.Build();
double constructionMs = stopwatch.Elapsed.TotalMilliseconds;
var examples = new Dictionary<string, string>
{
    ["one call"] = "workflow Send() { sendInvoice(invoice) }",
    ["member CRLF"] = "workflow Send() {\r\n    sendInvoice(invoice.id)\r\n}",
    ["duration"] = "workflow Send() { delay(250ms); sendInvoice(invoice) }",
    ["block and slot"] = "workflow Send() {\n  retry({ attempts: 3, delay: 10s }) {\n    sendInvoice(invoice)\n  } exhausted { alert(manager) }\n}",
    ["100 calls"] = "workflow Batch() {\n" + string.Concat(Enumerable.Repeat("    sendInvoice(invoice.id);\n", 100)) + "}"
};
var probes = new Dictionary<string, string>
{
    ["unclosed call"] = "workflow Send() {\n sendInvoice(",
    ["missing value"] = "workflow Send() { retry({ attempts: 3, delay: }) { sendInvoice(invoice) } }",
    ["member draft"] = "workflow Send() {\r\n    sendInvoice(invoice.",
    ["open slot"] = "workflow Send() { retry({ attempts: 3, delay: 10s }) { sendInvoice(invoice) } exhausted {",
    ["missing separator"] = "workflow Send() { a(x) b(y) }",
    ["duplicate option"] = "workflow Send() { retry({ attempts: 3, attempts: 2 }) { sendInvoice(invoice) } }",
    ["comment and UTF-16"] = "workflow Send() { /* 📦 */ sendInvoice(invoice) }",
    ["empty draft"] = "",
    ["full hosted invoice"] = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "invoice.elsa"))
};

object? Current(string source)
{
    try { return new ElsaScript.Parser(source).Parse(); }
    catch (ScriptError) { return null; }
}
object? GeneratedParse(string source) => Generated.TryParse(source, out var item, out _) ? item : null;
object? FluentParse(string source) => fluent.TryParse(source, out var item) ? item : null;

var engines = new (string Name, Func<string, object?> Parse)[]
{
    ("ElsaScript", Current), ("Parlot Fluent", FluentParse), ("Parlot generated", GeneratedParse)
};
var cold = engines.Select(e =>
{
    var t = Stopwatch.GetTimestamp();
    GC.KeepAlive(e.Parse(examples.First().Value));
    return new { e.Name, milliseconds = Stopwatch.GetElapsedTime(t).TotalMilliseconds };
}).ToArray();
var fidelity = new List<object>();
foreach (var (name, source) in examples)
{
    var parsed = new ElsaScript.Parser(source).Parse().Values.Single();
    var expected = Nodes(parsed.Body).Select(x => x.CallRange ??
        (x.LiteralRange is { } r ? (r.Start, r.Start + r.Length) : ((int, int)?)null))
        .Where(r => r.HasValue).Select(r => r!.Value).Distinct().OrderBy(r => r.Item1).ToArray();
    var all = new List<object>();
    foreach (var engine in engines.Skip(1))
    {
        if (engine.Parse(source) is not Site tree) throw new Exception($"Rejected shared input {name} in {engine.Name}");
        var actual = Sites(tree).Skip(1).Where(site => (site.Name != "block" && site.Name != "{}" && site.Children.Length == 1) ||
            char.IsAsciiDigit(site.Name[0])).Select(site => (site.From, site.To)).OrderBy(r => r.From).ToArray();
        if (!actual.SequenceEqual(expected)) throw new Exception($"Span mismatch for {name} in {engine.Name}");
        all.Add(new { engine.Name, count = actual.Length, exact = actual.SequenceEqual(expected),
            mismatches = expected.Except(actual).Select(r => source[r.Item1..r.Item2]).Take(4).ToArray(),
            extra = actual.Except(expected).Select(r => source[r.Item1..r.Item2]).Take(4).ToArray() });
    }
    fidelity.Add(new { name, expected = expected.Length, checks = all });
}

var diagnostics = probes.Select(pair =>
{
    var source = pair.Value;
    var current = "accepted";
    try { new ElsaScript.Parser(source).Parse(); } catch (ScriptError ex) { current = ex.Message; }
    var context = new ParseContext(new Scanner(source));
    var recognized = fluent.TryParse(context, out _, out var error);
    var position = context.Scanner.Cursor.FurthestPosition;
    var generated = Generated.TryParse(source, out _, out var fail);
    return new { name = pair.Key, current, fluent = recognized ? "accepted" : $"{position.Line}:{position.Column} {error?.Message ?? "syntax error"}",
        generated = generated ? "accepted" : $"{fail.Line}:{fail.Column} syntax error" };
}).ToArray();

var measurements = new List<object>();
foreach (var (name, source) in examples.Concat(probes.Take(3)))
{
    int count = name == "100 calls" ? 350 : 3500;
    var values = engines.ToDictionary(e => e.Name, _ => new List<(double ns, long bytes)>());
    foreach (var e in engines)
        for (int i = 0; i < Math.Min(400, count); i++) GC.KeepAlive(e.Parse(source));
    for (int round = 0; round < 7; round++)
    {
        for (int j = 0; j < engines.Length; j++)
        {
            var e = engines[(j + round) % engines.Length];
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++) GC.KeepAlive(e.Parse(source));
            var elapsed = Stopwatch.GetElapsedTime(start);
            values[e.Name].Add((elapsed.TotalNanoseconds / count, (GC.GetAllocatedBytesForCurrentThread() - before) / count));
        }
    }
    measurements.Add(new { name, characters = source.Length, count, engines = values.Select(item => new {
        name = item.Key, ns = Math.Round(item.Value.Select(i => i.ns).Order().ElementAt(3)),
        bytes = item.Value.Select(i => i.bytes).Order().ElementAt(3) }) });
}
Console.WriteLine(JsonSerializer.Serialize(new
{
    runtime = RuntimeInformation.FrameworkDescription, cpu = RuntimeInformation.ProcessArchitecture.ToString(),
    parlot = typeof(Scanner).Assembly.GetName().Version!.ToString(), constructionMs, cold, fidelity, diagnostics, measurements
}, new JsonSerializerOptions { WriteIndented = true }));

static IEnumerable<Syntax> Nodes(Syntax root) => root.Parts.SelectMany(Nodes).Prepend(root);
static IEnumerable<Site> Sites(Site root) => root.Children.SelectMany(Sites).Prepend(root);
