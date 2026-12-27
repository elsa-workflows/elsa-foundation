using Elsa.Persistence.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

internal static class RuntimeRegisteredWaitAcknowledgmentEfModule
{
    internal const string SchemaFamily = "RuntimeRegisteredWaitAcknowledgment";
    internal const string SchemaVersion = "1.0.0";
    internal const string TableName = "elsa_runtime_registered_wait_ack";

    internal static readonly EfSchemaChain Chain = EfSchemaChain.Of(typeof(RuntimeRegisteredWaitAcknowledgmentEfModule).Assembly, SchemaFamily);
}
