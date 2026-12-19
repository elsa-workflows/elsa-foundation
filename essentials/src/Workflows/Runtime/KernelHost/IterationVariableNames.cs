using System.Text;

namespace Elsa.Workflows.Runtime.KernelHost;

internal static class IterationVariableNames
{
    private const string Prefix = "@iteration:";

    internal static string Store(string owner, string name) => Prefix + Convert.ToHexString(Encoding.UTF8.GetBytes(owner)) + ":" + name;

    internal static string Expose(string key)
    {
        if (!key.StartsWith(Prefix, StringComparison.Ordinal)) return key;
        var separator = key.IndexOf(':', Prefix.Length);
        return separator >= 0 ? key[(separator + 1)..] : key;
    }
}
