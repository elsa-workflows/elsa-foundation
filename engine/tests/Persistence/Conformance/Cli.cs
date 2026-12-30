namespace Elsa.Workflows.Engine.Persistence.Conformance;

internal static class Cli
{
    public static Task<int> RunAsync(IStoreProvider provider, string[] args) =>
        StoreChecks.RunAsync(provider, args, [.. DeliveryChecks.Cases, .. ReadChecks.Cases, .. JobChecks.Cases((name, body) => TestHost.Case(name, body))]);
}
