using Kernel.Mongo;
using Kernel.Mongo.Run;
using Kernel.Store.Conformance;

// Usage (MongoDB 8.0 as a replica set; directConnection for a single node whose member name is the container's):
//   dotnet mongo/Kernel.Mongo.Run/bin/Release/net10.0/Kernel.Mongo.Run.dll "mongodb://localhost:<port>/?directConnection=true" semantic
//   ... <connection> stress 40 5000            the conformance stress test
//   ... <connection> stress-broken 15 1500     the same with the fence broken on purpose: it must fail
//   ... <connection> cost                      round trips of the reference runs
//   ... <connection> --fence-in-batch cost     the same with the fence in the bulk write
//   ... <connection> probe ...                 see Probes.cs

if (args.Length < 2)
{
    Console.Error.WriteLine("<connection> [--fence-in-batch] semantic|semantic-broken|stress|stress-broken|cost|probe ...");
    return 2;
}
var connection = args[0];
var rest = args.Skip(1).ToList();
var options = new MongoStoreOptions { FenceInBatch = rest.Remove("--fence-in-batch") };
// Switch off a remedy to see what it fixes (MONGO.md, M2 and M3).
if (rest.Remove("--no-abort")) MongoStore.AbortOnFailure = false;
if (rest.Remove("--no-backoff")) MongoStore.BackOffOnTransient = false;
if (rest.Remove("--labels-only")) MongoStore.LabelsOnly = true;
if (rest.Remove("--cuts-only")) MongoProvider.CutsOnly = true;
if (rest is ["native-job-result"])
{
    await NativeJobResultChecks.RunAsync(connection, options);
    return 0;
}
if (rest is ["first-job-root"] or ["scoped-job-result"] or ["scoped-input-order"] or ["scoped-suspend-admission"])
{
    await FirstJobRootChecks.RunAsync(connection, options, settle: rest[0] is "scoped-job-result" or "scoped-input-order", suspend: rest[0] == "scoped-suspend-admission", orderedResult: rest[0] == "scoped-input-order");
    return 0;
}
if (rest is ["job-root-admission"])
{
    await JobRootAdmissionChecks.RunAsync(connection, options);
    return 0;
}
if (rest is ["job-generation-format"])
{
    await JobGenerationChecks.RunAsync(connection, options);
    return 0;
}
if (rest is ["format-migration"])
{
    await FormatMigrationChecks.RunAsync(connection, options);
    return 0;
}
if (rest is ["node-registration"])
{
    await NodeRegistrationChecks.RunAsync(connection, options);
    return 0;
}
if (rest is ["node-formats"])
{
    await NodeFormatChecks.RunAsync(connection, options);
    return 0;
}
if (rest is ["version-services"])
{
    await VersionServiceChecks.RunAsync(connection, options);
    return 0;
}
if (rest is ["version-take"])
{
    await VersionTakeChecks.RunAsync(connection, options);
    return 0;
}
if (rest is ["probe", .. var probe]) return await Probes.RunAsync(connection, options, probe.ToArray());
using var provider = new MongoProvider(connection, options);
return await Cli.RunAsync(provider, rest.ToArray());
