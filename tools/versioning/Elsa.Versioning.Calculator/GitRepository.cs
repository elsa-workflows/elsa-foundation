using System.Text;
using System.Text.RegularExpressions;

namespace Elsa.Versioning.Calculator;

/// <summary>One entry of a commit's tree: a tracked file (or submodule) with its mode and object id.</summary>
public sealed record TreeEntry(string Path, string Mode, string ObjectId);

/// <summary>
/// Read-only access to a local git repository: the only way the calculator sees history.
/// </summary>
/// <remarks>
/// A version computation reads only git objects, so it does not depend on what is checked out, modified or
/// untracked (spec 150 FR-009). The opt-in candidate pack-input writer separately checks the local worktree it
/// refers to. These operations do not fetch, write git state, or contact a package feed (FR-006, FR-013, SC-008).
/// </remarks>
public sealed partial class GitRepository
{
    /// <summary>The only git object commands the calculator runs. None of them touches the network or writes.</summary>
    internal static readonly IReadOnlySet<string> ReadOnlyCommands = new HashSet<string>(StringComparer.Ordinal)
    {
        "cat-file", "ls-tree", "merge-base", "rev-parse"
    };

    private static readonly IReadOnlyDictionary<string, string> ExactLocalEnvironment = new Dictionary<string, string>
    {
        ["GIT_NO_LAZY_FETCH"] = "1",
        ["GIT_NO_REPLACE_OBJECTS"] = "1",
        ["GIT_ALLOW_PROTOCOL"] = string.Empty
    };

    private readonly IReadOnlyDictionary<string, string>? environment;

    public GitRepository(string directory) : this(directory, exactLocalObjects: false) { }

    internal GitRepository(string directory, bool exactLocalObjects)
    {
        Directory = Path.GetFullPath(directory);
        environment = exactLocalObjects ? ExactLocalEnvironment : null;
    }

    /// <summary>The directory git is run in; any directory inside the repository will do.</summary>
    public string Directory { get; }

    /// <summary>True when <paramref name="text"/> is a full object id, as the record stores commits.</summary>
    public static bool IsFullObjectId(string? text) => text is not null && ObjectIdPattern().IsMatch(text);

    /// <summary>The full commit id a revision names; fails when it names no commit.</summary>
    public string ResolveCommit(string revision)
    {
        var result = Run("rev-parse", "--verify", "--quiet", "--end-of-options", $"{revision}^{{commit}}");
        var commit = Encoding.UTF8.GetString(result.Output).Trim();
        if (result.ExitCode != 0 || !IsFullObjectId(commit))
            throw new InvalidOperationException($"'{revision}' does not name a commit in {Directory}.");

        return commit;
    }

    /// <summary>Observes the commit at an explicitly named local or remote-tracking branch ref.</summary>
    internal string ResolveBranchTip(string reference)
    {
        if (!reference.StartsWith("refs/heads/", StringComparison.Ordinal) && !reference.StartsWith("refs/remotes/", StringComparison.Ordinal))
            throw new ArgumentException($"'{reference}' must be a full local branch or remote-tracking ref name.");

        var name = Run("rev-parse", "--symbolic-full-name", "--verify", "--quiet", "--end-of-options", reference);
        if (name.ExitCode != 0 || !string.Equals(name.Text, reference, StringComparison.Ordinal))
            throw new ArgumentException($"'{reference}' does not name an exact branch ref in {Directory}.");

        var target = Run("rev-parse", "--verify", "--quiet", "--end-of-options", reference);
        if (target.ExitCode != 0 || !IsFullObjectId(target.Text))
            throw new ArgumentException($"'{reference}' has no object ID in {Directory}.");

        var type = Run("cat-file", "-t", target.Text);
        if (type.ExitCode != 0 || type.Text != "commit")
            throw new ArgumentException($"'{reference}' must point directly to a commit in {Directory}.");

        return target.Text;
    }

    /// <summary>Observes the checkout the optional candidate files will point to, without refreshing the index on disk.</summary>
    internal string RequireCandidateCheckout(string source)
    {
        var root = Run("rev-parse", "--show-toplevel");
        var checkout = Encoding.UTF8.GetString(root.Output);
        if (checkout.EndsWith('\n'))
        {
            checkout = checkout[..^1];
            if (OperatingSystem.IsWindows() && checkout.EndsWith('\r'))
                checkout = checkout[..^1];
        }
        if (root.ExitCode != 0 || !Path.IsPathFullyQualified(checkout) || ResolveCommit("HEAD") != source)
            throw new VersionGateException("Candidate pack inputs require a checkout at the pinned source commit.");

        var index = GitProcess.Run(checkout, ["ls-files", "-v", "-z"], environment: ExactLocalEnvironment);
        var entries = Encoding.UTF8.GetString(Require(index, "ls-files -v")).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        // Git emits S for skip-worktree and lowercase tags for assume-unchanged.
        if (entries.Any(entry => entry[0] == 'S' || char.IsAsciiLetterLower(entry[0])))
            throw new VersionGateException("Candidate pack inputs reject Git index entries marked assume-unchanged or skip-worktree.");

        var status = GitProcess.Run(checkout, ["--no-optional-locks", "-c", "core.fsmonitor=false", "status", "--porcelain=v1", "-z",
            "--untracked-files=all", "--ignore-submodules=none"], environment: ExactLocalEnvironment);
        if (status.ExitCode != 0)
            throw new InvalidOperationException("Could not check the candidate checkout status.");
        if (status.Output.Length != 0)
            throw new VersionGateException("Candidate pack inputs require a clean checkout without tracked changes or non-ignored untracked files.");

        return checkout;
    }

    /// <summary>True when the commit's object is present locally. A shallow clone lacks older ones.</summary>
    public bool HasCommit(string commit) => Run("cat-file", "-e", $"{commit}^{{commit}}").ExitCode == 0;

    /// <summary>True when <paramref name="ancestor"/> is <paramref name="descendant"/> or one of its ancestors.</summary>
    public bool IsAncestorOrSelf(string ancestor, string descendant)
    {
        var result = Run("merge-base", "--is-ancestor", ancestor, descendant);
        return result.ExitCode switch
        {
            0 => true,
            1 => false,
            _ => throw new InvalidOperationException($"git merge-base --is-ancestor {ancestor} {descendant} failed: {result.Error}")
        };
    }

    /// <summary>Every file and submodule in the commit's tree, with repository-relative paths.</summary>
    public IReadOnlyList<TreeEntry> ListTree(string commit)
    {
        var output = Encoding.UTF8.GetString(Require(Run("ls-tree", "-r", "-z", "--full-tree", commit), $"ls-tree {commit}"));
        var entries = new List<TreeEntry>();
        foreach (var record in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            // "<mode> SP <type> SP <object> TAB <path>"
            var tab = record.IndexOf('\t', StringComparison.Ordinal);
            var fields = record[..tab].Split(' ');
            entries.Add(new TreeEntry(record[(tab + 1)..], fields[0], fields[2]));
        }

        return entries;
    }

    /// <summary>The bytes of a blob, named by object id or by <c>&lt;revision&gt;:&lt;path&gt;</c>.</summary>
    public byte[] ReadBlob(string objectName) =>
        TryReadBlob(objectName) ?? throw new InvalidOperationException($"{objectName} names no file in {Directory}.");

    /// <summary>The bytes of a blob, or null when the name resolves to none.</summary>
    public byte[]? TryReadBlob(string objectName)
    {
        if (objectName.StartsWith('-'))
            throw new ArgumentException($"'{objectName}' is not an object name.", nameof(objectName));

        var result = Run("cat-file", "blob", objectName);
        return result.ExitCode == 0 ? result.Output : null;
    }

    /// <summary>
    /// One long-lived <c>git cat-file --batch</c> for reading many blobs: a process per blob costs more than the read
    /// once a computation derives a dependency map from hundreds of project and lock files (spec 259).
    /// </summary>
    internal BlobBatch OpenBlobBatch() =>
        ReadOnlyCommands.Contains("cat-file") ? new BlobBatch(Directory, environment) : throw new InvalidOperationException("git cat-file is not a read-only command the calculator may run.");

    private static byte[] Require(GitResult result, string what) =>
        result.ExitCode == 0 ? result.Output : throw new InvalidOperationException($"git {what} failed: {result.Error}");

    private GitResult Run(params string[] arguments) =>
        ReadOnlyCommands.Contains(arguments[0])
            ? GitProcess.Run(Directory, arguments, environment: environment)
            : throw new InvalidOperationException($"git {arguments[0]} is not a read-only command the calculator may run.");

    [GeneratedRegex("^(?:[0-9a-f]{40}|[0-9a-f]{64})$", RegexOptions.CultureInvariant)]
    private static partial Regex ObjectIdPattern();
}
