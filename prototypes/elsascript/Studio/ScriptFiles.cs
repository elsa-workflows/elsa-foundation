using System.Text;
using System.Text.Json.Nodes;

namespace Innovation.Studio;

internal sealed record SourceFile(string Name, string Source, string Revision, bool Writable);
internal sealed record SaveRequest(string Name, string Source, string? Revision);
internal sealed record RunRequest(string Name, string Revision, string Entry, JsonObject? Inputs, string? Artifact = null, string? Published = null);
internal sealed class RevisionConflict() : IOException("The file changed on disk. Your edits are still here. Copy them or reload the file before saving.");

internal class ScriptFiles(string path, bool writable, bool hosted = true, IReadOnlyCollection<string>? jsonFiles = null, string? singleFile = null)
{
    protected bool Hosted => hosted;
    protected string Location => Path.GetFileName(path);
    protected bool Writable => writable;
    private readonly HashSet<string> allowedJson = new(jsonFiles ?? [], StringComparer.Ordinal);
    private readonly object gate = new();
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));

    protected IEnumerable<string> Names() => Directory.EnumerateFiles(path)
        .Select(f => Path.GetFileName(f)).Where(name => Allowed(name) && (singleFile == null || name == singleFile)).Order(StringComparer.Ordinal);

    internal bool IsJson(string name) => name.EndsWith(".json", StringComparison.Ordinal) && Allowed(name) && allowedJson.Contains(name);

    public object ListScripts() => new { files = Names().Where(name => IsScript(name) || IsJson(name)).ToArray(), hosted, writable, singleFile, location = Path.GetFileName(path) };

    protected static bool IsScript(string name) => name.EndsWith(".elsa", StringComparison.Ordinal);

    private static bool Allowed(string name) => !string.IsNullOrWhiteSpace(name) &&
        (name.EndsWith(".elsa", StringComparison.Ordinal) || name.EndsWith(".json", StringComparison.Ordinal)) &&
        !name.StartsWith('.') && !name.Any(char.IsControl) && name.IndexOfAny(['/', '\\', ':']) == -1;

    private string Local(string name)
    {
        if (!Allowed(name) || singleFile != null && name != singleFile || hosted && !IsScript(name) && !IsJson(name)) throw new InvalidDataException("Choose a workflow filename in the mounted directory.");
        var file = Path.Combine(path, name);
        if (new FileInfo(file).LinkTarget != null) throw new InvalidDataException("Symbolic links cannot be opened.");
        return file;
    }

    public virtual SourceFile Read(string name)
    {
        var bytes = File.ReadAllBytes(Local(name));
        return new(name, Utf8.GetString(bytes).TrimStart('\uFEFF'), Digest(bytes),
            writable && name.EndsWith(".elsa", StringComparison.Ordinal));
    }

    public SourceFile Save(SaveRequest request)
    {
        if (!writable || !request.Name.EndsWith(".elsa", StringComparison.Ordinal))
            throw new InvalidDataException("This source is read-only.");
        if (request.Source.Length > 256000) throw new InvalidDataException("Source exceeds 256,000 characters.");
        var file = Local(request.Name);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        lock (gate)
        {
            try
            {
                var old = File.Exists(file) ? File.ReadAllBytes(file) : null;
                if ((old == null ? null : Digest(old)) != request.Revision) throw new RevisionConflict();
                var bom = old != null && old.AsSpan().StartsWith(Encoding.UTF8.Preamble);
                File.WriteAllText(temp, request.Source, new UTF8Encoding(bom, true));
                if (old != null)
                {
                    if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, File.GetUnixFileMode(file));
                    if (!File.ReadAllBytes(Local(request.Name)).AsSpan().SequenceEqual(old)) throw new RevisionConflict();
                }
                File.Move(temp, file, old != null);
                return Read(request.Name);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
