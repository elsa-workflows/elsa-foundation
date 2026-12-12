using Elsa.Docs.Reference;

// Generates the Reference layer of the Elsa 4 user documentation (website/docs/reference/) from the built assemblies.
// See tools/docs/reference/README.md for why it reads what it reads.
//
// Usage: dotnet run --project tools/docs/reference/Elsa.Docs.Reference [-- --check]
//   (no argument)  write website/docs/reference/ and remove pages that are no longer generated
//   --check        write nothing; exit 1 when a page is missing, different or no longer generated

var check = args.Contains("--check", StringComparer.Ordinal);
var unknown = args.Where(argument => argument != "--check").ToArray();
if (unknown.Length > 0)
{
    Console.Error.WriteLine($"Unknown argument(s): {string.Join(", ", unknown)}. Use --check, or no argument to write the pages.");
    return 2;
}

try
{
    var repo = Repository.Discover();
    Coverage.RequireEveryActivityProject(repo);

    var activities = ActivityReader.ReadAll();
    var pages = PageWriter.Render(activities);
    ManagedBlock[] blocks = [new("tools/docs/reference/README.md", "findings", PageWriter.Findings(activities))];
    if (check)
        return Pages.Check(repo, pages, blocks);
    Pages.WriteBlocks(repo, blocks);
    return Pages.Write(repo, pages);
}
catch (GeneratorException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
