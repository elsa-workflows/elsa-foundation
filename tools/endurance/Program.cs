using System.Runtime.InteropServices;
using Elsa.Endurance;

var settings = new ConfigurationBuilder().AddCommandLine(args).Build().Get<EnduranceSettings>(options => options.ErrorOnUnknownConfiguration = true);
if (settings?.Image is null)
{
    Console.Error.WriteLine("Name the image to test, such as --image elsaworkflows/elsa-essentials-host:4.0.0. The README lists the other options.");
    return 2;
}

if (Directory.Exists(settings.Output) && Directory.EnumerateFileSystemEntries(settings.Output).Any())
{
    Console.Error.WriteLine($"The folder {settings.Output} holds an earlier run. Name another one with --output, or empty it.");
    return 2;
}

// Ctrl+C ends the load early, and the run is still judged. A second one ends the run at once. Both ways clean up.
using var stop = new CancellationTokenSource();
using var abort = new CancellationTokenSource();
using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal);
using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal);
try { return await EnduranceRun.ExecuteAsync(settings, stop.Token, abort.Token) ? 0 : 1; }
catch (ArgumentException wrong)
{
    Console.Error.WriteLine(wrong.Message);
    return 2;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    Console.Error.WriteLine("Ended before the run could be judged.");
    return 2;
}

void OnSignal(PosixSignalContext signal)
{
    signal.Cancel = true;
    (stop.IsCancellationRequested ? abort : stop).Cancel();
}
