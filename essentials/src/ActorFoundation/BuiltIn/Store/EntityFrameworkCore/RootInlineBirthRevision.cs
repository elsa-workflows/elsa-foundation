namespace Kernel.EntityFramework;

internal static class RootInlineBirthRevision
{
    internal static string Columns(string baseColumns, bool sqlite)
    {
        var type = sqlite ? "INTEGER" : "bigint";
        return baseColumns.Replace(""" "Fingerprint" """.Trim(),
            $""" "FirstRevision" {type} NOT NULL DEFAULT 1 CHECK ("FirstRevision" > 0), "Fingerprint" """.Trim(),
            StringComparison.Ordinal);
    }
}
