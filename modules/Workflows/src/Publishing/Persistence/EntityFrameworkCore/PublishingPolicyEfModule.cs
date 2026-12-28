using Elsa.Persistence.EntityFrameworkCore;

namespace Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore;

/// <summary>Provider-safe sizes for the publication-policy table, and the ones the module's other tables share.</summary>
public static class PublishingPolicyEfModule
{
    public const string PolicyTableName = "elsa_publication_policies";
    public const string PolicyByIdentityIndexName = "IX_elsa_publication_policies_scope_policyKey";

    // The Publishing source contracts permit opaque IDs up to the shared 450-code-unit relational bound.
    public const int IdentityMaximumLength = 450;
    public const int HashMaximumLength = 64;
    public const int PolicyKeyMaximumLength = IdentityMaximumLength + 16;
    // Provider text columns contain EfRelationalIdentity's lossless Base64 projection. Base64 is
    // ASCII, so these bounds are character counts as well as byte counts for UTF-8 providers.
    public const int EncodedIdentityMaximumLength = 1200;
    public const int EncodedPolicyKeyMaximumLength = 1244;
    public const int SchemaVersionMaximumLength = 32;
    public const int EnumMaximumLength = 32;
    public const string SchemaVersion = "1.0.0";
    public const string SchemaFamily = "PublishingPolicy";
    /// <summary>The family's one chain, from this assembly's declaration: what every reader of the family checks and
    /// upcasts through.</summary>
    public static readonly EfSchemaChain Chain = EfSchemaChain.Of(typeof(PublishingPolicyEfModule).Assembly, SchemaFamily);
}
