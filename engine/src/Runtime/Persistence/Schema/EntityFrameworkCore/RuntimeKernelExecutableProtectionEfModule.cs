using Elsa.Persistence.EntityFramework;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

/// <summary>
/// One protection row per persistence scope and executable artifact a publication activated (#6350). The activation commit
/// opens the row, and a later switch that stops serving the artifact in every slot of the scope stamps it superseded.
/// A row keeps its executable from being deleted until it is released.
/// </summary>
internal static class RuntimeKernelExecutableProtectionEfModule
{
    internal const string SchemaFamily = "RuntimeKernelExecutableProtection";
    internal const string TableName = "elsa_runtime_kernel_executable_protection";
    internal const string SchemaVersion = "1.0.0";

    internal static readonly EfSchemaChain Chain = EfSchemaChain.Of(typeof(RuntimeKernelExecutableProtectionEfModule).Assembly, SchemaFamily);
}
