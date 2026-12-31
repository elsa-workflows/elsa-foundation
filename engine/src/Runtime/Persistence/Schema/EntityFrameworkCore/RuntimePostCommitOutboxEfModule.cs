using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Persistence.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;

/// <summary>Schema and bounded projection limits for the R20 post-commit outbox.</summary>
internal static class RuntimePostCommitOutboxEfModule
{
    public const string TableName = "elsa_runtime_post_commit_outbox";
    public const string SchemaVersion = "1.0.0";
    public const string SchemaFamily = "RuntimePostCommitOutbox";
    /// <summary>The family's one chain, from this assembly's declaration: what every reader of the family checks and
    /// upcasts through.</summary>
    public static readonly EfSchemaChain Chain = EfSchemaChain.Of(typeof(RuntimePostCommitOutboxEfModule).Assembly, SchemaFamily);
    public const int PhysicalIdentityMaximumLength = RuntimePostCommitOutboxIdentity.MaximumProjectionLength;
}
