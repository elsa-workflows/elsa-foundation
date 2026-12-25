using Kernel.Store.Conformance;

// The conformance suite against the reference, the in-memory store:
//   dotnet run -c Release --project essentials/tests/ActorFoundation/Store/ConformanceRun -- semantic
//   dotnet ... stress 40 5000
//   dotnet ... stress-broken 15 1500
return await Cli.RunAsync(new InMemoryProvider(), args);
