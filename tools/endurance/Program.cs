using System.Runtime.InteropServices;
using Elsa.Endurance;

// Ctrl+C ends the load early, and the run is still judged if the load had started. A second one ends the run at once. Both ways clean up.
using var stop = new CancellationTokenSource();
using var abort = new CancellationTokenSource();
using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal);
using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal);
try { return (int)await EnduranceRun.ExecuteAsync(ReadSettings(args), stop.Token, abort.Token); }
catch (OperationCanceledException) when (stop.IsCancellationRequested) { return NotJudged("Ended before the run could be judged."); }
catch (ArgumentException wrong) { return NotJudged(wrong.Message); }
catch (Exception failed) { return NotJudged(failed.ToString()); }

static EnduranceSettings ReadSettings(string[] args)
{
    var settings = new ConfigurationBuilder().AddCommandLine(args).Build().Get<EnduranceSettings>(options => options.ErrorOnUnknownConfiguration = true);
    if (settings?.Image is null)
        throw new ArgumentException("Name the image to test, such as --image elsaworkflows/elsa-essentials-host:4.0.0. The README lists the other options.");
    if (Directory.Exists(settings.Output) && Directory.EnumerateFileSystemEntries(settings.Output).Any())
        throw new ArgumentException($"The folder {settings.Output} holds an earlier run. Name another one with --output, or empty it.");
    return settings;
}

static int NotJudged(string reason)
{
    Console.Error.WriteLine(reason);
    return (int)Verdict.NotJudged;
}

void OnSignal(PosixSignalContext signal)
{
    signal.Cancel = true;
    (stop.IsCancellationRequested ? abort : stop).Cancel();
}
