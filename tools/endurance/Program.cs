using System.Runtime.InteropServices;
using Elsa.Endurance;

var settings = new ConfigurationBuilder().AddCommandLine(args).Build().Get<EnduranceSettings>(options => options.ErrorOnUnknownConfiguration = true);
if (settings?.Image is null)
{
    Console.Error.WriteLine("Name the image to test, such as --image elsaworkflows/elsa-essentials-host:4.0.0. The README lists the other options.");
    return 2;
}

// Ctrl+C ends the load early, and the run is still judged. A second one ends the run at once. Both ways clean up.
using var stop = new CancellationTokenSource();
using var abort = new CancellationTokenSource();
using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal);
using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal);
return await EnduranceRun.ExecuteAsync(settings, stop.Token, abort.Token) ? 0 : 1;

void OnSignal(PosixSignalContext signal)
{
    signal.Cancel = true;
    (stop.IsCancellationRequested ? abort : stop).Cancel();
}
