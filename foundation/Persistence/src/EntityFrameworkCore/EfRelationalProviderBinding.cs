using Elsa.Persistence.Core.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Elsa.Persistence.EntityFrameworkCore;

/// <summary>
/// Invokes the host's <c>UseSqlite</c>, <c>UseSqlServer</c>, <c>UseNpgsql</c>, or <c>UseMySQL</c> extension without
/// this policy package referencing a provider engine. The host (or test/tooling project) must
/// reference exactly one provider package so the extension type can be loaded.
/// </summary>
public static class EfRelationalProviderBinding
{
    // Cache executable factory code by the actual provider delegate type, not an assembly name.
    // Weak ownership permits provider unload; configuration and migration assemblies are arguments,
    // never cache keys or captured constants in this process-wide preparation.
    private static readonly ConditionalWeakTable<Type, RelationalConfigureFactories> ConfigureFactories = new();
    private static readonly ConditionalWeakTable<Type, MethodInfo> ExtensionMethods = new();
    /// <summary>
    /// The one configuration key a host whose modules arrive as packages selects its engine with.
    /// Nuplane's own key, not an Elsa one: every EF module package declares the <c>ef-provider</c>
    /// capability in its <c>nuplane.json</c>, and Nuplane is what turns the selection into a root package.
    /// Defined here because this is the type that owns the engine vocabulary the options are named in.
    /// </summary>
    public const string CapabilitySelectionKey = "Nuplane:Capabilities:ef-provider";

    /// <summary>
    /// One provider's reflection target: the extension type that carries the <c>Use*</c> overload, the overload's
    /// name, and the NuGet package a host adds to supply both. For all four default packs the engine assembly is
    /// named after its package, so <see cref="PackageId"/> also names the assembly to load. Binding and validation
    /// resolve through the same descriptor, so a validated provider is one that will configure.
    /// </summary>
    private sealed record ProviderEngine(string ExtensionTypeName, string MethodName, string PackageId, bool SupportsSchemas = true)
    {
        public string AssemblyQualifiedTypeName => $"{ExtensionTypeName}, {PackageId}";
    }

    private static readonly ProviderEngine SqliteEngine = new(
        "Microsoft.EntityFrameworkCore.SqliteDbContextOptionsBuilderExtensions",
        "UseSqlite",
        "Microsoft.EntityFrameworkCore.Sqlite",
        // SQLite has no schemas: a qualified name there addresses an attached database file, not a namespace.
        SupportsSchemas: false);

    private static readonly ProviderEngine SqlServerEngine = new(
        "Microsoft.EntityFrameworkCore.SqlServerDbContextOptionsExtensions",
        "UseSqlServer",
        "Microsoft.EntityFrameworkCore.SqlServer");

    private static readonly ProviderEngine PostgreSqlEngine = new(
        "Microsoft.EntityFrameworkCore.NpgsqlDbContextOptionsBuilderExtensions",
        "UseNpgsql",
        "Npgsql.EntityFrameworkCore.PostgreSQL");

    private static readonly ProviderEngine MySqlEngine = new(
        "Microsoft.EntityFrameworkCore.MySQLDbContextOptionsExtensions",
        "UseMySQL",
        "MySql.EntityFrameworkCore");

    public static void UseSqlite(DbContextOptionsBuilder builder, string connectionString, string historyTableName, string? migrationsAssembly = null, string? schema = null) =>
        Bind(builder, SqliteEngine, connectionString, historyTableName, Named(migrationsAssembly), schema);

    public static void UseSqlServer(DbContextOptionsBuilder builder, string connectionString, string historyTableName, string? migrationsAssembly = null, string? schema = null) =>
        Bind(builder, SqlServerEngine, connectionString, historyTableName, Named(migrationsAssembly), schema);

    public static void UseNpgsql(DbContextOptionsBuilder builder, string connectionString, string historyTableName, string? migrationsAssembly = null, string? schema = null) =>
        Bind(builder, PostgreSqlEngine, connectionString, historyTableName, Named(migrationsAssembly), schema);

    public static void UseMySql(DbContextOptionsBuilder builder, string connectionString, string historyTableName, string? migrationsAssembly = null, string? schema = null) =>
        Bind(builder, MySqlEngine, connectionString, historyTableName, Named(migrationsAssembly), schema);

    /// <summary>
    /// Binds <paramref name="provider"/>, putting the module's tables and its own migrations history table in
    /// <paramref name="schema"/> when one is given, and reading migrations from the assembly EF Core loads by
    /// <paramref name="migrationsAssembly"/>'s name, or from the context's own assembly when none is given. A schema is
    /// ignored on SQLite, which has none. A PostgreSQL context takes its connections from <paramref name="dataSources"/>
    /// when the host has them. A module binding reads its migrations from the assembly itself instead, through
    /// <see cref="UseMigrationsFrom"/>.
    /// </summary>
    public static void Use(
        DbContextOptionsBuilder builder,
        string provider,
        string connectionString,
        string historyTableName,
        string? migrationsAssembly = null,
        string? schema = null,
        IPostgreSqlDataSources? dataSources = null) =>
        Bind(builder, provider, connectionString, historyTableName, Named(migrationsAssembly), schema, dataSources);

    /// <summary>
    /// Binds <paramref name="provider"/> as <see cref="Use"/> does, reading migrations from
    /// <paramref name="migrationsAssembly"/> itself rather than from an assembly of its name, or from the context's own
    /// assembly when it is <see langword="null"/>. Every module binding binds through here.
    /// </summary>
    /// <remarks>
    /// EF Core resolves a migrations assembly given by name with <see cref="Assembly.Load(AssemblyName)"/> from its own load
    /// context, so which generation of a module a name reaches depends on where EF Core was loaded. Where two generations
    /// are loaded - a package upgraded in place - and EF Core is bound from the previous release's load context, as it was
    /// while each EF module package carried EF Core in its own graph, the name reaches the previous release, whose
    /// migrations are keyed to the previous release's context type: the new context would see none, so <c>Validate</c>
    /// would pass over every migration it has pending and <c>AutoMigrate</c> would apply nothing.
    /// Given the assembly, EF Core reads exactly the generation the module was bound with, wherever it runs.
    /// </remarks>
    public static void UseMigrationsFrom(
        DbContextOptionsBuilder builder,
        string provider,
        string connectionString,
        string historyTableName,
        Assembly? migrationsAssembly,
        string? schema = null,
        IPostgreSqlDataSources? dataSources = null) =>
        Bind(builder, provider, connectionString, historyTableName, migrationsAssembly is null ? null : Expression.Constant(migrationsAssembly, typeof(Assembly)), schema, dataSources);

    /// <summary>
    /// Resolves what <see cref="Use"/> and <see cref="UseMigrationsFrom"/> would reflect over for <paramref name="provider"/>
    /// — the engine assembly, its <c>Use*</c> overload, and the relational options methods the binding calls: the history
    /// table, and the migrations assembly both by name and by assembly — without configuring a context or opening a
    /// connection. Returns <c>null</c> when the provider binds both ways, and otherwise a message naming the missing
    /// assembly or method and the package to add.
    /// </summary>
    public static string? DescribeBindingFailure(string provider)
    {
        try
        {
            var method = ResolveExtensionMethod(EngineFor(provider));
            var optionsBuilderType = method.GetParameters()[2].ParameterType.GenericTypeArguments[0];
            ResolveMigrationsHistoryTable(optionsBuilderType);
            ResolveMigrationsAssembly(optionsBuilderType, typeof(string));
            ResolveMigrationsAssembly(optionsBuilderType, typeof(Assembly));
            return null;
        }
        catch (Exception failure) when (failure is InvalidOperationException or ArgumentException)
        {
            return failure.Message;
        }
    }

    /// <summary>
    /// Picks what a module registers for the provider a host named, typically the registration of its derived context
    /// for that dialect. Every module matches provider names here, so they all accept the same aliases and refuse an
    /// unknown provider with the same message.
    /// </summary>
    public static T Select<T>(string provider, string owner, T sqlite, T sqlServer, T postgreSql, T mySql)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        return Normalize(provider) switch
        {
            "sqlite" => sqlite,
            "sqlserver" => sqlServer,
            "postgresql" => postgreSql,
            "mysql" => mySql,
            _ => throw new ArgumentException(
                $"Unknown {owner} EF provider '{provider}'. Expected Sqlite, SqlServer, PostgreSql, or MySql.",
                nameof(provider))
        };
    }

    public static string Normalize(string provider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        return provider.Trim().ToLowerInvariant() switch
        {
            "sqlite" or "microsoft.entityframeworkcore.sqlite" => "sqlite",
            "sqlserver" or "sql server" or "mssql" or "microsoft.entityframeworkcore.sqlserver" => "sqlserver",
            "postgresql" or "postgres" or "npgsql" or "npgsql.entityframeworkcore.postgresql" => "postgresql",
            "mysql" or "my sql" or "mysql.entityframeworkcore" => "mysql",
            var value => value
        };
    }

    public static string ExpectedProviderName(string provider) =>
        Select(provider, "relational", EfProviderNames.Sqlite, EfProviderNames.SqlServer, EfProviderNames.PostgreSql, EfProviderNames.MySql);

    /// <summary>The NuGet package a host must reference for <paramref name="provider"/> to bind.</summary>
    public static string ProviderPackageId(string provider) => EngineFor(provider).PackageId;

    private static ProviderEngine EngineFor(string provider) =>
        Select(provider, "relational", SqliteEngine, SqlServerEngine, PostgreSqlEngine, MySqlEngine);

    /// <summary>A migrations assembly given by name, or none when the name is blank.</summary>
    private static ConstantExpression? Named(string? migrationsAssembly) =>
        string.IsNullOrWhiteSpace(migrationsAssembly) ? null : Expression.Constant(migrationsAssembly, typeof(string));

    private static void Bind(
        DbContextOptionsBuilder builder,
        string provider,
        string connectionString,
        string historyTableName,
        ConstantExpression? migrationsAssembly,
        string? schema,
        IPostgreSqlDataSources? dataSources)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(historyTableName);
        var engine = EngineFor(provider);
        Bind(builder, engine, connectionString, historyTableName, migrationsAssembly, schema);
        if (engine == PostgreSqlEngine && dataSources is not null)
            builder.AddInterceptors(new EfPostgreSqlDataSourceInterceptor(dataSources));
    }

    /// <param name="migrationsAssembly">
    /// The argument of the options builder's <c>MigrationsAssembly</c> overload of its type - a name or the assembly itself
    /// - or <see langword="null"/> for the context's own assembly.
    /// </param>
    private static void Bind(
        DbContextOptionsBuilder builder,
        ProviderEngine engine,
        string connectionString,
        string historyTableName,
        ConstantExpression? migrationsAssembly,
        string? schema)
    {
        if (!engine.SupportsSchemas || string.IsNullOrWhiteSpace(schema))
            schema = null;

        var method = ResolveExtensionMethod(engine);
        var actionType = method.GetParameters()[2].ParameterType;
        var configure = BuildRelationalConfigure(actionType, historyTableName, migrationsAssembly, schema);
        method.Invoke(null, [builder, connectionString, configure]);
        builder.ReplaceService<IModelSource, EfRelationalModelSource>();
        // EF logs these as errors before the store has seen them. Hosts that start together lose races for the same rows
        // as a matter of course, and the store then reads the winner; a failure nobody handles is logged by who gives up.
        builder.ConfigureWarnings(warnings => warnings.Log(
            (RelationalEventId.CommandError, LogLevel.Debug),
            (RelationalEventId.TransactionError, LogLevel.Debug),
            (CoreEventId.QueryIterationFailed, LogLevel.Debug),
            (CoreEventId.SaveChangesFailed, LogLevel.Debug)));
        // Microsoft.Data.Sqlite can lend one pooled connection to two opens that check out at once (#2209).
        if (engine == SqliteEngine)
            EfSqliteSerialOpenInterceptor.EnsureAdded(builder);
        if (engine == SqlServerEngine || engine == MySqlEngine)
        {
            EfServerDriverInterceptor.EnsureAdded(builder);
            EfSessionResetInterceptor.EnsureAdded(builder);
        }

        if (schema is null)
            return;

        // The context reads this back in OnModelCreating; the replacement puts the scaffolded, schema-less
        // migration operations in the same schema.
        ((IDbContextOptionsBuilderInfrastructure)builder).AddOrUpdateExtension(new EfSchemaOptionsExtension(schema));
        builder.ReplaceService<IMigrationsAssembly, EfSchemaMigrationsAssembly>();
        // Migrations are scaffolded against a schema-less context on purpose, so that one migration set applies
        // into whatever schema a host picks. The model snapshot they carry therefore differs from the running
        // model by exactly the default schema, and EF reads that difference as un-migrated model drift and
        // refuses to migrate. Real drift is still caught where the schema is not in play: the model-versus-
        // migrations test in CI, and `tools/ef/module-migrate.sh pending`.
        builder.ConfigureWarnings(warnings => warnings.Ignore(RelationalEventId.PendingModelChangesWarning));
    }

    private static MethodInfo ResolveExtensionMethod(ProviderEngine engine)
    {
        var extensionType = Type.GetType(engine.AssemblyQualifiedTypeName, throwOnError: false)
                            ?? FindLoadedType(engine)
                            ?? LoadType(engine)
                            ?? throw EngineMissing(engine);

        return ExtensionMethods.GetValue(extensionType, type => ResolveExtensionMethod(engine, type));
    }

    private static MethodInfo ResolveExtensionMethod(ProviderEngine engine, Type extensionType) =>
        extensionType
                   .GetMethods(BindingFlags.Public | BindingFlags.Static)
                   .FirstOrDefault(candidate =>
                       candidate.Name == engine.MethodName &&
                       candidate.GetParameters() is { Length: 3 } parameters &&
                       parameters[0].ParameterType == typeof(DbContextOptionsBuilder) &&
                       parameters[1].ParameterType == typeof(string) &&
                       parameters[2].ParameterType.IsGenericType &&
                       parameters[2].ParameterType.GetGenericTypeDefinition() == typeof(Action<>))
               ?? throw ExtensionMethodMissing(engine, extensionType);

    private static Delegate BuildRelationalConfigure(
        Type actionType,
        string historyTableName,
        ConstantExpression? migrationsAssembly,
        string? schema)
        => ConfigureFactories.GetValue(actionType, static type => new RelationalConfigureFactories(type))
            .Create(historyTableName, schema, migrationsAssembly);

    private sealed class RelationalConfigureFactories(Type actionType)
    {
        private readonly Lazy<Func<string, string?, object?, Delegate>> _withoutAssembly =
            new(() => CompileRelationalConfigureFactory(actionType, null));
        private readonly Lazy<Func<string, string?, object?, Delegate>> _withName =
            new(() => CompileRelationalConfigureFactory(actionType, typeof(string)));
        private readonly Lazy<Func<string, string?, object?, Delegate>> _withAssembly =
            new(() => CompileRelationalConfigureFactory(actionType, typeof(Assembly)));

        public Delegate Create(string historyTableName, string? schema, ConstantExpression? migrationsAssembly)
        {
            var factory = migrationsAssembly is null ? _withoutAssembly :
                migrationsAssembly.Type == typeof(string) ? _withName : _withAssembly;
            return factory.Value(historyTableName, schema, migrationsAssembly?.Value);
        }
    }

    private static Func<string, string?, object?, Delegate> CompileRelationalConfigureFactory(Type actionType, Type? migrationsType)
    {
        var optionsBuilderType = actionType.GenericTypeArguments[0];
        var parameter = Expression.Parameter(optionsBuilderType, "relational");
        var historyTableName = Expression.Parameter(typeof(string), "historyTableName");
        var schema = Expression.Parameter(typeof(string), "schema");
        var migrationsAssembly = Expression.Parameter(typeof(object), "migrationsAssembly");
        // The module's own history table goes in the module's own schema, so the history a validate reads is the
        // history the tables beside it were created from.
        Expression body = Expression.Call(
            parameter,
            ResolveMigrationsHistoryTable(optionsBuilderType),
            historyTableName,
            schema);

        // One overload, never both: EF Core resolves a name before it looks at an assembly, so a name beside an assembly
        // would reach an assembly of that name from EF Core's own load context after all.
        if (migrationsType is not null)
            body = Expression.Call(body, ResolveMigrationsAssembly(optionsBuilderType, migrationsType), Expression.Convert(migrationsAssembly, migrationsType));

        var configure = Expression.Lambda(actionType, body, parameter);
        return Expression.Lambda<Func<string, string?, object?, Delegate>>(
            Expression.Convert(configure, typeof(Delegate)), historyTableName, schema, migrationsAssembly).Compile();
    }

    private static MethodInfo ResolveMigrationsHistoryTable(Type optionsBuilderType) =>
        optionsBuilderType
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(method =>
                method.Name == "MigrationsHistoryTable" &&
                method.GetParameters() is { Length: 2 } parameters &&
                parameters[0].ParameterType == typeof(string) &&
                parameters[1].ParameterType == typeof(string))
        ?? throw new InvalidOperationException(
            $"{optionsBuilderType.FullName} does not expose MigrationsHistoryTable(string, string).");

    /// <summary>The options builder's <c>MigrationsAssembly</c> overload that takes <paramref name="argument"/>: a name or an assembly.</summary>
    private static MethodInfo ResolveMigrationsAssembly(Type optionsBuilderType, Type argument) =>
        optionsBuilderType
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(method =>
                method.Name == "MigrationsAssembly" &&
                method.GetParameters() is { Length: 1 } parameters &&
                parameters[0].ParameterType == argument)
        ?? throw new InvalidOperationException(
            $"{optionsBuilderType.FullName} does not expose MigrationsAssembly({argument.Name}).");

    private static Type? FindLoadedType(ProviderEngine engine)
    {
        var assembly = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(candidate =>
                string.Equals(candidate.GetName().Name, engine.PackageId, StringComparison.Ordinal));
        return assembly?.GetType(engine.ExtensionTypeName, throwOnError: false);
    }

    private static Type? LoadType(ProviderEngine engine)
    {
        try
        {
            return Assembly.Load(engine.PackageId).GetType(engine.ExtensionTypeName, throwOnError: false);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (FileLoadException)
        {
            return null;
        }
        catch (BadImageFormatException)
        {
            return null;
        }
        catch (TypeLoadException)
        {
            return null;
        }
        catch (ReflectionTypeLoadException)
        {
            return null;
        }
    }

    /// <summary>
    /// The two shapes a host can have, and the one sentence each needs. A compiled-in host adds the package
    /// reference; a host whose modules arrive as packages selects the engine with one key and every EF module
    /// package's <c>nuplane.json</c> turns that into a root — naming the engine as an explicit
    /// root still works and still wins. Both are stated, because this message is thrown from inside a
    /// closure that cannot tell which host it is in.
    /// </summary>
    private static InvalidOperationException EngineMissing(ProviderEngine engine) =>
        new($"assembly '{engine.PackageId}' is not loaded, so '{engine.ExtensionTypeName}.{engine.MethodName}' cannot be bound. " +
            $"Add <PackageReference Include=\"{engine.PackageId}\" /> to the host project. " +
            $"A host whose modules arrive as packages instead sets {CapabilitySelectionKey} to one of Sqlite, " +
            "SqlServer, PostgreSql or MySql (or names the engine package as an explicit root in its package closure). " +
            "The module and policy packages stay provider-free.");

    private static InvalidOperationException ExtensionMethodMissing(ProviderEngine engine, Type extensionType) =>
        new($"'{extensionType.FullName}' loaded from '{extensionType.Assembly.GetName().Name} {extensionType.Assembly.GetName().Version}' exposes no " +
            $"{engine.MethodName}(DbContextOptionsBuilder, string, Action<T>) overload. " +
            $"The referenced {engine.PackageId} version is not the one this Elsa build binds against.");
}
