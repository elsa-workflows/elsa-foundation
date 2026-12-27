using Elsa.Persistence.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

internal static class RuntimeExecutablePinEfModule
{
    internal const string SchemaFamily = "RuntimeExecutablePin";
    internal const string TableName = "elsa_runtime_executable_pin";
    internal const string SchemaVersion = "1.0.0";

    internal static readonly EfSchemaChain Chain = EfSchemaChain.Of(typeof(RuntimeExecutablePinEfModule).Assembly, SchemaFamily);
}
