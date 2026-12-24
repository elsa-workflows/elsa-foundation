namespace Elsa.Hosting;

/// <summary>Settings of <see cref="ElsaBuilder.UseEmbedded"/>.</summary>
public sealed class ElsaEmbeddedOptions
{
    /// <summary>What Elsa does with its database tables when the app starts.</summary>
    public ElsaSchemaMode SchemaMode { get; set; } = ElsaSchemaMode.ValidateOnly;
}

/// <summary>What Elsa does with its database tables when the app starts.</summary>
public enum ElsaSchemaMode
{
    /// <summary>Only check them. The app does not start when a migration is missing, and its database user needs no permission to create tables.</summary>
    ValidateOnly,

    /// <summary>Apply missing migrations first. Meant for development.</summary>
    ApplyMigrations
}
