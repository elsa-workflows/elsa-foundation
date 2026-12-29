// The Elsa 3 workflows migration CLI (spec 1237), installed as the .NET tool elsa3-migration:
// elsa3-migration workflows inventory <export> [--out <dir>] [--all-versions]
using Elsa3.Migration.Cli;

// Ctrl+C cancels the run instead of ending the process, so the run removes its temporary folder, database and staging folder.
using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler cancel = (_, press) =>
{
    press.Cancel = true;
    cancellation.Cancel();
};
Console.CancelKeyPress += cancel;
try
{
    return await MigrationCommandLine.RunAsync(args, Console.Out, Console.Error, CliHostWiring.Create(), cancellation.Token);
}
finally
{
    Console.CancelKeyPress -= cancel;
}
