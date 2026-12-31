using Elsa.Persistence.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

internal static class RuntimeEventPublicationEfModule
{
    internal const string SchemaFamily = "RuntimeEventPublication";
    internal const string SchemaVersion = "1.0.0";
    internal const string TableName = "elsa_runtime_event_publication";

    internal static readonly EfSchemaChain Chain = EfSchemaChain.Of(typeof(RuntimeEventPublicationEfModule).Assembly, SchemaFamily);
}
