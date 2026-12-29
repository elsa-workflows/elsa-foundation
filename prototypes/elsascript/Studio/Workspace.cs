using System.Text;
using System.Text.Json.Nodes;
using ElsaScript;
using Kernel.Native;

namespace Innovation.Studio;

internal sealed record SourceFile(string Name, string Source, string Revision, bool Writable);
internal sealed record SaveRequest(string Name, string Source, string? Revision);
internal sealed record RunRequest(string Name, string Revision, string Entry, JsonObject? Inputs, string? Artifact = null, string? Published = null);
internal sealed record EventReply(string Id, System.Text.Json.JsonElement Payload);
internal sealed record Decision(string Task, string Value);
internal sealed class RevisionConflict() : IOException("The file changed on disk. Your edits are still here. Copy them or reload the file before saving.");

/// <summary>One local user and one trusted, nonrecursive directory or immutable package per process.</summary>
internal sealed class Workspace(string path, bool packaged, bool writable, bool hosted = false)
{
    internal const string Example = "OrderDispatch.cs";
    private readonly WorkflowPackage? package = packaged ? WorkflowPackage.Load(path) : null;
    private readonly object gate = new();
    private readonly SemaphoreSlim running = new(1);
    private Session? pending;
    private string? runningFile, runningRevision;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public object List()
    {
        IEnumerable<string> names = package?.Sources.Keys ?? Directory.EnumerateFiles(path)
            .Select(f => Path.GetFileName(f)).Where(Allowed);
        var files = names.Order(StringComparer.Ordinal).AsEnumerable();
        return new { files = (hosted ? files.Where(IsScript) : package == null ? files.Append(Example) : files).ToArray(),
            hosted, writable, package = package?.Manifest, location = Path.GetFileName(path) };
    }

    private static bool IsScript(string name) => name.EndsWith(".elsa", StringComparison.Ordinal);

    private static bool Allowed(string name) => !string.IsNullOrWhiteSpace(name) &&
        (name.EndsWith(".elsa", StringComparison.Ordinal) || name.EndsWith(".json", StringComparison.Ordinal)) &&
        !name.StartsWith('.') && !name.Any(char.IsControl) && name.IndexOfAny(['/', '\\', ':']) == -1;

    private string Local(string name)
    {
        if (packaged || !Allowed(name) || hosted && !IsScript(name)) throw new InvalidDataException("Choose a workflow filename in the mounted directory.");
        var file = Path.Combine(path, name);
        if (new FileInfo(file).LinkTarget != null) throw new InvalidDataException("Symbolic links cannot be opened.");
        return file;
    }

    public SourceFile Read(string name)
    {
        if (!hosted && name == Example)
        {
            using var stream = typeof(OrderDispatch).Assembly.GetManifestResourceStream("ElsaScript.Studio.OrderDispatch.cs")!;
            using var reader = new StreamReader(stream);
            var code = reader.ReadToEnd();
            return new(name, code, WorkflowSources.Revision(code), false);
        }
        if (package != null)
        {
            if (!package.Sources.TryGetValue(name, out var text)) throw new InvalidDataException("Unknown package entry.");
            return new(name, text, WorkflowSources.Revision(text), false);
        }
        var bytes = File.ReadAllBytes(Local(name));
        return new(name, Utf8.GetString(bytes).TrimStart('\uFEFF'), WorkflowSources.Digest(bytes),
            writable && name.EndsWith(".elsa", StringComparison.Ordinal));
    }

    public SourceFile Save(SaveRequest request)
    {
        if (!writable || packaged || !request.Name.EndsWith(".elsa", StringComparison.Ordinal))
            throw new InvalidDataException("This source is read-only.");
        if (request.Source.Length > 256000) throw new InvalidDataException("Source exceeds 256,000 characters.");
        var file = Local(request.Name);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        lock (gate)
        {
            try
            {
                var old = File.Exists(file) ? File.ReadAllBytes(file) : null;
                if ((old == null ? null : WorkflowSources.Digest(old)) != request.Revision) throw new RevisionConflict();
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

    public async Task<object> Run(RunRequest request, Func<object, Task> report)
    {
        var file = Read(request.Name);
        if (request.Revision != file.Revision) throw new RevisionConflict();
        if (!file.Name.EndsWith(".elsa", StringComparison.Ordinal) ||
            package != null && !package.Manifest.Workflows.Any(w => w.File == file.Name && w.Entry == request.Entry))
            throw new InvalidDataException("Select an executable ElsaScript entry.");
        var script = Script.Compile(file.Source, Contracts.Create());
        if (!script.Workflows.ContainsKey(request.Entry)) throw new InvalidDataException("Unknown entry.");
        var session = Session.Create(file.Source, request.Entry, request.Inputs ?? Contracts.Defaults(request.Entry), new());
        await running.WaitAsync();
        try
        {
            if (pending != null) throw new InvalidOperationException("A run is waiting for input. Reload to review it.");
            runningFile = file.Name;
            runningRevision = file.Revision;
            var count = 0;
            string? last = null;
            await session.Pump(async cp =>
            {
                var frames = string.Join(",", cp.Live.Values.Select(p => $"{p.Frame}/{p.Sequence}"));
                if (last == frames || count > 24) return;
                last = frames;
                count++;
                // Observe a real turn before dispatching its pending operations. Only the local UI is paced.
                await report(new { cp.RunId, session.Entry, status = "Running", active = count <= 24 ? Active(session) : [],
                    file = runningFile, revision = runningRevision });
                if (count <= 12) await Task.Delay(cp.Live.Count >= 4 ? 600 : 300);
            });
            return Describe(session);
        }
        finally { running.Release(); }
    }

    public async Task<object> Pending()
    {
        await running.WaitAsync();
        try { return new { run = pending == null ? null : Describe(pending) }; }
        finally { running.Release(); }
    }

    public async Task<object> Resume(EventReply reply)
    {
        await running.WaitAsync();
        try
        {
            var session = pending ?? throw new InvalidDataException("This event wait has expired. Reload to refresh.");
            await session.Resume(reply.Id, reply.Payload);
            return Describe(session);
        }
        finally { running.Release(); }
    }

    public async Task<object> Decide(Decision decision)
    {
        await running.WaitAsync();
        try
        {
            var session = pending ?? throw new InvalidDataException("This approval has expired. Reload to refresh.");
            var task = session.Run.Pending.SingleOrDefault(r => r.Operation == "requestApproval" && session.TaskId(r) == decision.Task)
                ?? throw new InvalidDataException("This approval has expired. Reload to refresh.");
            await session.Decide(decision.Task, task.Text(0), decision.Value);
            return Describe(session);
        }
        finally { running.Release(); }
    }

    private static object[] Active(Session session) => session.Run.Live.Values
        .Select(p => new { p.Name, p.At.Line, p.At.Column }).Distinct().ToArray();

    private object Describe(Session session)
    {
        var task = session.Run.Pending.FirstOrDefault(r => r.Operation == "requestApproval");
        var key = task == null ? null : session.TaskId(task);
        var ev = session.Run.Waits.Values.FirstOrDefault();
        var wait = ev == null ? null : new { ev.Id, ev.Key, ev.Stamp, ev.Description };
        pending = key == null && wait == null ? null : session;
        return new { session.Run.RunId, status = session.Run.Status.ToString(), session.Run.Output, task = key,
            owner = task?.Text(0), report = task?[1], session.World.PeakChecks, session.Entry,
            file = runningFile, revision = runningRevision, active = Active(session), session.Run.Fault,
            wait, virtualMilliseconds = session.Run.Now, registered = session.Run.Invoked.Distinct() };
    }
}
