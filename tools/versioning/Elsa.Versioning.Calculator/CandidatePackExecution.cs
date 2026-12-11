using System.ComponentModel;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Elsa.Versioning.Calculator;

/// <summary>Executes a typed candidate plan with a local package source, inside its owned scratch directory.</summary>
internal static class CandidatePackExecution
{
    private const string ValidatorScript = "validate_candidate.py";

    public static void CreateScratch(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return;
        }

        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new InvalidOperationException("Could not identify the candidate pack scratch owner.");
        const InheritanceFlags inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var security = new DirectorySecurity();
        security.SetOwner(owner);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl, inheritance,
            PropagationFlags.None, AccessControlType.Allow));

        var directory = new DirectoryInfo(path);
        directory.Create(security);
        var actual = directory.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        var rules = actual.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
        if (!actual.AreAccessRulesProtected || !owner.Equals(actual.GetOwner(typeof(SecurityIdentifier))) || rules is not [var rule] ||
            !owner.Equals(rule.IdentityReference) || rule.AccessControlType != AccessControlType.Allow ||
            rule.FileSystemRights != FileSystemRights.FullControl || rule.InheritanceFlags != inheritance ||
            rule.PropagationFlags != PropagationFlags.None)
            throw new InvalidOperationException("Could not create an owner-only candidate pack scratch directory.");
    }

    public static void Run(string sourceCheckout, string source, byte[] pinnedSolution, string[] buildProjects,
        string scratch, string offlinePackages, Action recheckPackInputs)
    {
        var packed = Directory.CreateDirectory(Path.Join(scratch, "nuget")).FullName;
        if (buildProjects.Length == 0)
            return;

        var work = Directory.CreateDirectory(Path.Join(scratch, "pack-work")).FullName;
        var validator = ExtractValidator(work);
        var python = OperatingSystem.IsWindows() ? "python" : "python3";
        recheckPackInputs();
        RunProcess(python, ["-S", validator, "--help"], work, work, "bundled validator preflight");

        var checkout = Path.Join(work, "source");
        recheckPackInputs();
        RunProcess("git", ["clone", "--local", "--shared", "--no-checkout", "--no-tags", "--template=", "--", sourceCheckout, checkout],
            sourceCheckout, work, "local clone");
        RunProcess("git", ["-c", "core.autocrlf=false", "-c", "core.hooksPath=.git/no-hooks", "checkout", "--detach", source],
            checkout, work, "detached checkout");

        var isolated = new GitRepository(checkout, exactLocalObjects: true);
        var solution = Path.Join(checkout, CandidatePackInputs.SolutionName);
        var filter = Path.Join(work, "build.slnf");
        File.WriteAllText(filter, CandidatePackInputs.RenderFilter(Path.GetRelativePath(work, solution), buildProjects));

        // Use an explicit local source and ignore the machine's NuGet configuration and caches.
        var config = Path.Join(work, "NuGet.config");
        File.WriteAllText(config, """
            <configuration>
              <packageSources><clear /></packageSources>
              <auditSources><clear /></auditSources>
              <fallbackPackageFolders><clear /></fallbackPackageFolders>
            </configuration>
            """);
        var properties = new[]
        {
            $"-p:CustomBeforeDirectoryBuildProps={Path.Join(scratch, "candidate-pack.props")}",
            "-p:WarningsNotAsErrors=NU1603", "-nodeReuse:false", "-p:UseSharedCompilation=false"
        };

        Phase("restore", "dotnet", ["restore", filter, "--locked-mode", "--configfile", config, "--source", offlinePackages,
            "-p:RestoreAdditionalProjectSources=", .. properties]);
        Phase("build", "dotnet", ["build", filter, "-c", "Release", "--no-restore", .. properties]);
        foreach (var project in buildProjects)
        {
            Phase($"pack {project}", "dotnet",
                ["pack", Path.Join(checkout, project), "-c", "Release", "--no-build", $"-p:PackageOutputPath={packed}", .. properties]);
        }

        Phase("staged package validation", python, ["-S", validator, Path.Join(scratch, "candidate-plan.json"), packed], work);
        Directory.Delete(work, recursive: true);

        void Phase(string name, string command, string[] arguments, string? directory = null)
        {
            Check();
            RunProcess(command, arguments, directory ?? checkout, work, name);
            Check();
        }

        void Check()
        {
            recheckPackInputs();
            isolated.RequireCandidateCheckout(source);
            CandidatePackInputs.RequireMatchingSolution(solution, pinnedSolution);
        }
    }

    private static string ExtractValidator(string work)
    {
        var directory = Directory.CreateDirectory(Path.Join(work, "package-evidence")).FullName;
        var type = typeof(CandidatePackExecution);
        foreach (var script in new[] { "collect.py", ValidatorScript })
        {
            using var resource = type.Assembly.GetManifestResourceStream(type, $"PackageEvidence.{script}") ??
                throw new InvalidOperationException($"The Calculator build is missing its bundled package evidence file {script}.");
            using var destination = File.Create(Path.Join(directory, script));
            resource.CopyTo(destination);
        }
        return Path.Join(directory, ValidatorScript);
    }

    private static void RunProcess(string command, string[] arguments, string checkout, string work, string phase)
    {
        var startInfo = new ProcessStartInfo(command)
        {
            WorkingDirectory = checkout,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        startInfo.Environment.Clear();
        foreach (var name in new[] { "PATH", "SystemRoot", "WINDIR" })
        {
            if (Environment.GetEnvironmentVariable(name) is { } value)
                startInfo.Environment[name] = value;
        }
        var temporary = Directory.CreateDirectory(Path.Join(work, "tmp")).FullName;
        startInfo.Environment["TMPDIR"] = temporary;
        startInfo.Environment["TEMP"] = temporary;
        startInfo.Environment["TMP"] = temporary;
        startInfo.Environment["DOTNET_CLI_HOME"] = work;
        startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        startInfo.Environment["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "true";
        startInfo.Environment["DOTNET_NOLOGO"] = "1";
        startInfo.Environment["NUGET_PACKAGES"] = Path.Join(work, "packages");
        startInfo.Environment["NUGET_HTTP_CACHE_PATH"] = Path.Join(work, "http-cache");
        startInfo.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        startInfo.Environment["GIT_ALLOW_PROTOCOL"] = "file";
        startInfo.Environment["GIT_NO_LAZY_FETCH"] = "1";
        startInfo.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = Path.Join(work, "no-global-git-config");

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
                throw new InvalidOperationException($"Could not start candidate {phase}.");
        }
        catch (Win32Exception exception)
        {
            throw new InvalidOperationException($"Could not start candidate {phase}: {exception.Message}", exception);
        }
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Candidate {phase} failed (exit {process.ExitCode}).\n{output.GetAwaiter().GetResult()}{error.GetAwaiter().GetResult()}");
        output.GetAwaiter().GetResult();
        error.GetAwaiter().GetResult();
    }
}
