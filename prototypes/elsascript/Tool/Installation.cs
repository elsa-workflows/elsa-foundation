using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ElsaScript.Cli;

internal sealed partial class Project
{
    private sealed record Permission(string Source, string Lock);
    public string? SingleFile { get; }
    public bool Restored => restoredLock != null;
    private string? restoredLock;
    private string? restoredFrom;
    private string PermissionFile => Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".elsascript", "automatic", Hash("0.12\n" + manifest) + ".json");

    private static Manifest FromHeader(ScriptRequirements header) =>
        new() { Packages = header.Packages, Features = header.Features };

    public void ValidateSource(string source)
    {
        var header = ScriptRequirements.Read(source);
        if (SingleFile == null)
        {
            if (!header.IsEmpty) throw new ScriptError(header.Locations.Values.First(), "Open the standalone file directly with elsascript studio FILE.elsa.");
            return;
        }
        foreach (var (name, version) in header.Packages)
            if (Settings.Packages.GetValueOrDefault(name) != version) Changed("package", name);
        foreach (var (name, options) in header.Features)
            if (!JsonNode.DeepEquals(Settings.Features.GetValueOrDefault(name), options)) Changed("feature", name);
        if (header.Packages.Count != Settings.Packages.Count || header.Features.Count != Settings.Features.Count)
            throw new ScriptError(new(1,1), "Host requirements changed. Restore the missing declarations or use a new file for this configuration.");

        void Changed(string kind, string name) =>
            throw new ScriptError(header.Locations[kind + ":" + name],
                $"Host requirements changed for {name}. Restore the approved {kind} or use a new file for this configuration.");
    }

    private static string SourceLocation(string value)
    {
        if (Directory.Exists(value)) return CanonicalDirectory(Path.GetFullPath(value));
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https"
            && uri.UserInfo == "" && uri.Query == "" && uri.Fragment == "") return uri.AbsoluteUri;
        throw new ArgumentException("Supply a local NuGet directory or an HTTPS service index without credentials.");
    }

    private string Describe() => string.Join("\n", Settings.Packages.Select(p => $"  {p.Key} {p.Value}")
        .Concat(Settings.Features.Select(f => $"  Feature {f.Key} ({string.Join(", ", f.Value.Select(v => v.Key))})")));

    public bool DescribeOrExtract(Command command, Output output)
    {
        switch (command.Name)
        {
            case "requirements":
                output.Print(new { Settings.Packages, Settings.Features, automatic = File.Exists(PermissionFile) }, Describe());
                return true;
            case "forget":
                if (File.Exists(PermissionFile)) File.Delete(PermissionFile);
                output.Print(new { automatic = false }, "Automatic installation disabled. Existing workspace trust is unchanged.");
                return true;
            case "init":
                if (SingleFile == null) throw new InvalidDataException("Choose a workflow with inline package declarations.");
                var source = File.ReadAllText(Source(SingleFile));
                ValidateSource(source);
                var dir = Path.GetFullPath(command.Get("--output") ?? Path.GetFileNameWithoutExtension(SingleFile));
                if (Directory.Exists(dir) || File.Exists(dir)) throw new IOException("Choose a new project directory.");
                Directory.CreateDirectory(dir);
                var offset = ScriptRequirements.Read(source).BodyOffset;
                File.WriteAllText(Path.Join(dir, SingleFile), source[offset..]);
                File.WriteAllText(Path.Join(dir, "elsascript.json"), manifest + "\n");
                var original = File.Exists(LockFile) ? LockFile : Portable;
                if (File.Exists(original)) File.Copy(original, Path.Join(dir, "elsascript.lock.json"));
                output.Print(new { directory = dir }, $"Created {dir}. Review and restore the project before use.");
                return true;
            default: return false;
        }
    }

    public async Task PrepareAsync(Command command, CancellationToken token)
    {
        var explicitRestore = command.Name == "restore";
        if (Settings.Packages.Count == 0)
        {
            if (explicitRestore) throw new InvalidOperationException("Declare packages before restoring.");
            return;
        }
        if (SingleFile != null && File.Exists(Profile) && File.ReadAllText(Profile) != manifest)
            throw new InvalidDataException("Requirements changed. Keep this workspace for existing runs and use a new file or directory.");
        if (command.Has("--lock") && SingleFile == null) throw new ArgumentException("Projects already have a portable lock.");
        if (!explicitRestore && File.Exists(Trust) && File.Exists(LockFile))
        {
            if (SingleFile != null && File.Exists(Portable) && File.ReadAllText(Portable) != File.ReadAllText(LockFile))
                throw new InvalidDataException("The portable lock conflicts with the trusted workspace.");
            return; // Load rechecks the stamp, lock and every assembly.
        }
        if (!explicitRestore && command.Name is not ("run" or "check" or "studio"))
            throw new InvalidOperationException("Run restore --source DIR --trust first.");
        var requested = command.Get("--source") ?? Environment.GetEnvironmentVariable("ELSASCRIPT_SOURCE");
        var source = requested == null ? null : SourceLocation(requested);
        string? approved = null;
        if (!explicitRestore && File.Exists(PermissionFile))
        {
            var permission = JsonSerializer.Deserialize<Permission>(File.ReadAllText(PermissionFile), Json)
                ?? throw new InvalidDataException("Invalid automatic installation approval.");
            if (source != null && permission.Source != source)
                throw new InvalidDataException("Source differs from your automatic installation approval.");
            source = permission.Source;
            approved = permission.Lock;
        }
        if (source == null)
            throw new InvalidOperationException($"Review dependencies and restore with --source DIR --trust or set ELSASCRIPT_SOURCE.\n{Describe()}");
        if (!explicitRestore && approved == null)
        {
            if (command.Json || Console.IsInputRedirected || Console.IsErrorRedirected)
                throw new InvalidOperationException("Review dependencies and run restore with --source and --trust before unattended use.");
            Console.Error.WriteLine($"Install from {source}?\n{Describe()}\nThese packages run with your permissions.");
            Console.Error.Write("Trust for this workspace only? [y/N] ");
            if ((await Console.In.ReadLineAsync(token))?.Trim().ToLowerInvariant() is not ("yes" or "y"))
                throw new InvalidOperationException("Installation declined.");
        }
        restoredLock = await RestoreAsync(source, approved, token);
        restoredFrom = source;
    }

    public void Confirm(Command command)
    {
        if (!Restored) return;
        var data = File.ReadAllText(LockFile);
        if (data != restoredLock) throw new InvalidDataException("The dependency lock changed during installation.");
        Directory.CreateDirectory(Path.GetDirectoryName(Trust)!);
        AtomicWrite(Trust, Encoding.UTF8.GetBytes(Stamp(data)));
        if (SingleFile != null) AtomicWrite(Profile, Encoding.UTF8.GetBytes(manifest));
        if (command.Has("--lock")) AtomicWrite(Portable, Encoding.UTF8.GetBytes(data));
        if (!command.Has("--remember")) return;
        Directory.CreateDirectory(Path.GetDirectoryName(PermissionFile)!);
        AtomicWrite(PermissionFile, JsonSerializer.SerializeToUtf8Bytes(new Permission(restoredFrom!, data), Json));
    }
}
