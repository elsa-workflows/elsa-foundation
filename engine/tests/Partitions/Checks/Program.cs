using Elsa.Workflows.Engine.Partitions.Checks;
using Elsa.Workflows.Engine.Partitions.Checks.Contracts;
using InMemoryProvider = Elsa.Workflows.Engine.Persistence.Conformance.InMemoryProvider;

// The runtime conformance suite against the reference, the built-in runtime, on the in-memory store:
//   dotnet run -c Release --project engine/tests/Partitions/Checks -- semantic
//   dotnet ... semantic-broken
//   dotnet ... stress 20 2000
//   dotnet ... stress-broken 10 1000
if (args is ["scope-rounds"]) return await ScopeRoundChecks.RunAsync();
if (args is ["set-gain"]) return await SetGainChecks.RunAsync();
if (args is ["set-release"]) return await SetReleaseChecks.RunAsync();
if (args is ["contracts"]) return ContractBoundaryCheck.Run();
if (args.Contains("semantic", StringComparer.Ordinal) && ContractBoundaryCheck.Run() != 0) return 1;
if (args.Contains("semantic", StringComparer.Ordinal) && await WorkflowActorChecks.RunAsync() != 0) return 1;
if (args.Contains("semantic", StringComparer.Ordinal) && await LoopYieldCheck.RunAsync() != 0) return 1;
if (args.Contains("semantic", StringComparer.Ordinal) && await ScopeRoundChecks.RunAsync() != 0) return 1;
if (args.Contains("semantic", StringComparer.Ordinal) && await SetGainChecks.RunAsync() != 0) return 1;
if (args.Contains("semantic", StringComparer.Ordinal) && await SetReleaseChecks.RunAsync() != 0) return 1;
if (args.Contains("semantic", StringComparer.Ordinal) && await FixedHostHeartbeatCheck.RunAsync() != 0) return 1;
if (args.Contains("semantic", StringComparer.Ordinal) && await WatchdogChecks.RunAsync() != 0) return 1;
return await Elsa.Workflows.Engine.Partitions.Checks.Cli.RunAsync(new BuiltInProvider(), new InMemoryProvider(), args);
