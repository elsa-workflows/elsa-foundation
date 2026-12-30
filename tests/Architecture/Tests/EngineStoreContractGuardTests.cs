using System.Text.RegularExpressions;
using Xunit;
using static Elsa.Architecture.Tests.RepoPaths;

namespace Elsa.Architecture.Tests;

/// <summary>
/// The actor runtime and workflow engine keep database technology in providers so a non-relational store
/// can implement their contracts (ADRs 0102 and 0105).
/// </summary>
public sealed partial class EngineStoreContractGuardTests
{
    [Theory]
    [InlineData("foundation/Actors/src/Actors", "Admissions/SharedStoreTransaction.cs")]
    [InlineData("engine/src/Elsa.Workflows.Engine", "Actors/IEngineStore.cs")]
    public void Contract_NamesNoDatabaseTechnology(string directory, string contract)
    {
        var project = Path.GetFullPath(Path.Join(RepoRoot, directory));
        var sources = Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(project, "*.csproj"))
            .Where(path => !IsBuildOutput(path)).ToArray();
        Assert.Contains(Path.GetFullPath(Path.Join(project, contract)), sources);
        Assert.Contains(sources, path => Path.GetExtension(path) == ".csproj");

        var offenders = sources.Where(path => File.ReadLines(path).Any(NamesDatabaseTechnology))
            .Select(path => Path.GetRelativePath(RepoRoot, path)).Order(StringComparer.Ordinal).ToArray();

        Assert.True(offenders.Length == 0,
            $"The storage contract in {directory} must not use ADO.NET, EF Core or a database driver. Move this into a provider:" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Theory]
    [InlineData("using System.Data.Common;", true)]
    [InlineData("Func<DbTransaction, ValueTask> write", true)]
    [InlineData("using Microsoft.EntityFrameworkCore;", true)]
    [InlineData("using Npgsql;", true)]
    [InlineData("Func<IDbContextTransaction, ValueTask> write", true)]
    [InlineData("""<PackageReference Include="MongoDB.Driver" />""", true)]
    [InlineData("""<PackageReference Include="Microsoft.Data.Sqlite" />""", true)]
    [InlineData("Func<SharedStoreTransaction, ValueTask> write", false)]
    [InlineData("return row; // as on MongoDB", false)]
    [InlineData("    /// <summary>MySQL cancels a query.</summary>", false)]
    public void Pattern_FindsDatabaseTechnology(string source, bool expected) => Assert.Equal(expected, NamesDatabaseTechnology(source));

    // A comment may compare databases.
    private static bool NamesDatabaseTechnology(string line) => DatabaseTechnology().IsMatch(line.Split("//", 2)[0]);

    [GeneratedRegex(@"\bSystem\.Data\b|\bI?Db(Transaction|Connection|Command|DataReader|DataSource|Parameter|Batch|Set|Context|ContextTransaction|Exception)\b|\bDatabaseFacade\b|\bSqlConnection\b|\bMicrosoft\.(EntityFrameworkCore|Data)\b|\bNpgsql|\bSqlite(Connection|Transaction|Exception)\b|\bMySql|\bMongoDB\b")]
    private static partial Regex DatabaseTechnology();
}
