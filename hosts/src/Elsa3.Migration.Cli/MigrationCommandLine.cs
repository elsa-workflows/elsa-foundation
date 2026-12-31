using System.CommandLine;
using System.Reflection;
using Elsa3.Migration.Tooling;

namespace Elsa3.Migration.Cli;

/// <summary>
/// The command line of contracts/cli.md: <c>workflows inventory</c> and <c>workflows assess</c>, their argument rules,
/// the exit codes (FR-004), and the printed output path or refusal line (FR-005).
/// </summary>
internal static class MigrationCommandLine
{
    /// <summary>The exit code of a run cancelled with Ctrl+C (128 + SIGINT, as shells report it).</summary>
    public const int CancelledExitCode = 130;

    /// <summary>The exit code of a run that stopped on an unexpected error (contracts/cli.md).</summary>
    public const int FailedExitCode = 3;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, HostWiring wiring, CancellationToken cancellationToken)
    {
        var export = new Argument<string>("export") { Description = "An Elsa 3 export: a folder (searched recursively for *.json) or a .zip." };
        var outPath = new Option<string>("--out")
        {
            Description = "The output folder; only report.json, report.html and migrated/ are replaced.",
            DefaultValueFactory = _ => MigrationRequest.DefaultOutputPath
        };
        var allVersions = new Option<bool>("--all-versions") { Description = "Converts every version instead of the latest published and the pinned ones." };
        var sourceTimeZone = new Option<string?>("--source-time-zone")
        {
            Description = "The Elsa 3 server's IANA time zone, for example Europe/Amsterdam: Elsa 3 local date and time in scripts is converted in that zone instead of refused. Applies to this run's converter only."
        };
        var sourceHttpTimeout = new Option<TimeSpan?>("--source-http-timeout")
        {
            Description = "How long the Elsa 3 server waited for the answer to an HTTP request, for example 00:01:40 (100 seconds, .NET's default). Without it, workflows that send HTTP requests are refused. Applies to this run's converter only."
        };
        var alsoAsWorkflow = new Option<string[]>("--also-as-workflow")
        {
            Description = "The definition id of a reusable workflow that other workflows also start by that id: it migrates to its activity and to a workflow with the same id that runs the activity. Repeat the option for each one."
        };

        MigrationRequest? request = null;
        Command Subcommand(string name, MigrationCommand command, string description)
        {
            var subcommand = new Command(name, description) { export, outPath, allVersions, sourceTimeZone, sourceHttpTimeout, alsoAsWorkflow };
            subcommand.SetAction(parse => request = new MigrationRequest(
                command,
                parse.GetValue(export) ?? string.Empty,
                parse.GetValue(outPath) ?? string.Empty,
                parse.GetValue(allVersions),
                ToolVersion(),
                parse.GetValue(sourceTimeZone),
                parse.GetValue(sourceHttpTimeout))
            {
                AlsoAsWorkflow = parse.GetValue(alsoAsWorkflow) ?? []
            });
            return subcommand;
        }

        var workflows = new Command("workflows", "Elsa 3 workflow definitions.")
        {
            Subcommand("inventory", MigrationCommand.Inventory, "Test-migrates an export on the migration host's committed composition."),
            Subcommand("assess", MigrationCommand.Assess, "As inventory, with the migration host's local configuration sources and features. Your own features need a clone of elsa-foundation.")
        };
        var root = new RootCommand("The Elsa 3 workflows migration CLI.") { workflows };

        var parsed = root.Parse(args);
        if (parsed.Errors.Count > 0)
            return Refuse(error, new(MigrationRefusal.Arguments, parsed.Errors[0].Message));

        // Help and version print and end here; every other valid line sets the request.
        var invoked = await parsed.InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, cancellationToken);
        if (request is null)
            return invoked;

        MigrationRunResult result;
        try
        {
            result = await Elsa3MigrationRun.RunAsync(request, wiring, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            error.WriteLine("elsa3-migration: cancelled; --out was left as it was.");
            return CancelledExitCode;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // A cancellation another exception wraps is still a cancellation.
            error.WriteLine("elsa3-migration: cancelled; --out was left as it was.");
            return CancelledExitCode;
        }
        catch (Exception exception)
        {
            // Never the message or the stack: either can quote a setting value or definition content (FR-019).
            error.WriteLine($"elsa3-migration: failed: the run stopped on an unexpected {exception.GetType().Name}; no report was written and --out was left as it was.");
            return FailedExitCode;
        }

        if (result.Refusal is { } refusal)
            return Refuse(error, refusal);

        output.WriteLine($"Suspected secrets: {result.SuspectedSecrets}, listed in the report without their values. The search is not complete: none found does not prove that there are none.");
        output.WriteLine(result.OutputPath);
        return result.ExitCode;
    }

    private static int Refuse(TextWriter error, MigrationRefusal refusal)
    {
        error.WriteLine(refusal.ToLine());
        return Elsa3MigrationRun.RefusedExitCode;
    }

    /// <summary>The CLI's informational version, written into the report's <c>tool.version</c>.</summary>
    private static string ToolVersion() =>
        typeof(MigrationCommandLine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(MigrationCommandLine).Assembly.GetName().Version?.ToString()
        ?? "0.0.0";
}
