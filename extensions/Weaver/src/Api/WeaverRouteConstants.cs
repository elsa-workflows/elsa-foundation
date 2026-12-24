namespace Elsa.Weaver.Api;

internal static class WeaverRouteConstants
{
    internal const string Prefix = "_elsa/weaver";

    internal static string GetRoute(string path) => string.Join('/', Prefix, path.TrimStart('/'));
}
