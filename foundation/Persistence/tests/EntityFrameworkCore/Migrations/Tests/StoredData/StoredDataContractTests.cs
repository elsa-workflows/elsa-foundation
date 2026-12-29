using Elsa.Persistence.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.Migrations.Tests.StoredData;

/// <summary>
/// Compares what Elsa stores with the recorded contracts in <c>Contracts</c>: the JSON of every document in a declared
/// content column, the values of the enum columns, and what the workflow engine keeps for its runs. Renaming a class or
/// moving it changes no contract; renaming a stored property or an enum value does.
/// </summary>
/// <remarks>docs/serialization.md says how to change a stored document on purpose.</remarks>
public sealed class StoredDataContractTests
{
    private const string Update = "ELSA_UPDATE_STORED_DATA_CONTRACTS";
    private const string UpdateCommand =
        $"{Update}=1 dotnet test foundation/Persistence/tests/EntityFrameworkCore/Migrations/Tests --filter StoredDataContractTests";

    private static readonly IReadOnlyList<EfSchemaFamilyDescriptor> Families =
        EfSchemaFamilyCatalog.Discover([.. ModuleContextCatalog.Modules, typeof(EfSchemaFinalization).Assembly]);

    private static readonly IReadOnlyList<(string Module, IProperty Property)> Properties = ReadProperties();

    [Fact]
    public void Every_declared_content_column_says_which_documents_it_holds()
    {
        var declared = Properties.Where(column => IsContent(column.Property) && !IsTyped(column.Property)).Select(column => Name(column.Property)).ToHashSet();

        Assert.True(declared.SetEquals(StoredColumns.All.Keys),
            $"{nameof(StoredColumns)} lists the documents of every column that a schema family declares as content." +
            $"{Environment.NewLine}Not listed: {string.Join(", ", declared.Except(StoredColumns.All.Keys).Order(StringComparer.Ordinal))}" +
            $"{Environment.NewLine}Listed, but not declared: {string.Join(", ", StoredColumns.All.Keys.Except(declared).Order(StringComparer.Ordinal))}");
    }

    [Fact]
    public void Every_listed_enum_column_exists() =>
        Assert.Empty(StoredEnums.Numbers.Keys.Concat(StoredEnums.Names.Keys).Except(Properties.Select(column => Name(column.Property))));

    [Fact]
    public void What_Elsa_stores_matches_the_recorded_contracts()
    {
        var actual = Contracts();
        if (Environment.GetEnvironmentVariable(Update) == "1")
        {
            Directory.CreateDirectory(ContractsDirectory);
            foreach (var file in Directory.EnumerateFiles(ContractsDirectory))
                File.Delete(file);
            foreach (var (file, lines) in actual)
                File.WriteAllLines(Path.Combine(ContractsDirectory, file), lines);
            return;
        }

        var recorded = Directory.EnumerateFiles(ContractsDirectory).ToDictionary(path => Path.GetFileName(path), File.ReadAllLines);
        var differences = recorded.Keys.Union(actual.Keys).Order(StringComparer.Ordinal)
            .SelectMany(file => Differences(Facts(recorded.GetValueOrDefault(file, [])), Facts(actual.GetValueOrDefault(file, []))))
            .ToArray();

        Assert.True(differences.Length == 0,
            $"What Elsa stores no longer matches the recorded contracts (- recorded, + now):{Environment.NewLine}" +
            $"{string.Join(Environment.NewLine, differences)}{Environment.NewLine}{Environment.NewLine}" +
            "Databases already hold the recorded form. If you did not mean to change it, keep the stored name with [JsonPropertyName] or " +
            "[JsonStringEnumMemberName], or keep the number of the enum value. A new name for the same number changes nothing that is stored." + Environment.NewLine +
            $"To record the form it has now, run the command below. docs/serialization.md says what a change on purpose needs.{Environment.NewLine}{UpdateCommand}");
    }

    private static IEnumerable<string> Differences(IReadOnlyList<string> recorded, IReadOnlyList<string> actual) =>
        recorded.Except(actual).Select(fact => $"- {fact}").Concat(actual.Except(recorded).Select(fact => $"+ {fact}"));

    /// <summary>The indented lines, each with the heading above it.</summary>
    private static string[] Facts(IEnumerable<string> lines)
    {
        var heading = "";
        return [.. lines.Select(line => line.StartsWith(' ') ? $"{heading}{line}" : heading = line).Where(fact => fact != heading)];
    }

    /// <summary>The contracts by file: one for each module, one for the table every module has, and one for the engine's runs.</summary>
    private static SortedDictionary<string, List<string>> Contracts()
    {
        var files = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (module, property) in Properties.DistinctBy(column => Name(column.Property)).OrderBy(column => Name(column.Property), StringComparer.Ordinal))
        {
            var file = Name(property).StartsWith(StoredColumns.FinalizationTable, StringComparison.Ordinal) ? "SchemaFinalization.txt" : $"{module}.txt";
            if (IsContent(property))
                AddDocuments(file, Name(property), IsTyped(property) ? new(StoredColumns.TypedProperties, [property.ClrType]) : StoredColumns.All[Name(property)]);
            else if (StoredEnums.Names.TryGetValue(Name(property), out var named))
                Add(file, Name(property), named);
            else if (StoredEnums.Numbers.GetValueOrDefault(Name(property), Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType) is { IsEnum: true } numbered)
                Add(file, Name(property), JsonShape.EnumNumbers(numbered));
        }

        const string engine = "Engine.txt";
        foreach (var (name, documents) in EngineDocuments.All)
            AddDocuments(engine, name, documents);
        foreach (var (name, type) in EngineDocuments.Numbers)
            Add(engine, name, JsonShape.EnumNumbers(StoredDocument.TypeNamed(type)));
        foreach (var (name, values) in EngineDocuments.Texts)
            Add(engine, name, values.Distinct().Order(StringComparer.Ordinal));

        foreach (var (alias, lines) in StoredValues.All())
            Add("Values.txt", alias, lines);
        return files;

        void AddDocuments(string file, string name, StoredColumn column)
        {
            if (column.NoContract is { } reason)
                Add(file, name, [$"no contract: {reason}"]);
            foreach (var document in column.Documents)
                Add(file, document.Label is { } label ? $"{name} ({label})" : name, JsonShape.Lines(document.Type, column.Options));
        }

        void Add(string file, string heading, IEnumerable<string> lines)
        {
            if (!files.TryGetValue(file, out var contract))
                files[file] = contract = [];
            contract.AddRange([heading, .. lines.Select(line => $"  {line}")]);
        }
    }

    private static List<(string, IProperty)> ReadProperties()
    {
        var properties = new List<(string, IProperty)>();
        foreach (var type in ModuleContextCatalog.Contexts("Sqlite"))
        {
            using var context = ModuleContextCatalog.Create(type, ModuleContextCatalog.PlaceholderConnection("Sqlite"));
            properties.AddRange(context.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties())
                .Select(property => (type.Name.Replace("SqliteDbContext", ""), property)));
        }

        return properties;
    }

    private static bool IsContent(IProperty property) => Families
        .SelectMany(family => family.ContentColumns)
        .Any(column => column.Entity == property.DeclaringType.ClrType && column.Name == property.Name);

    /// <summary>The property has the type of the document, and a converter reads and writes the JSON.</summary>
    private static bool IsTyped(IProperty property) => property.ClrType != typeof(string);

    private static string Name(IProperty property)
    {
        var table = property.DeclaringType.GetTableName()!;
        return $"{(table.StartsWith(StoredColumns.FinalizationTable, StringComparison.Ordinal) ? $"{StoredColumns.FinalizationTable}*" : table)}.{property.GetColumnName()}";
    }

    private static string ContractsDirectory => EfModuleDescriptorTests.RepoPath(
        "foundation", "Persistence", "tests", "EntityFrameworkCore", "Migrations", "Tests", "StoredData", "Contracts");
}
