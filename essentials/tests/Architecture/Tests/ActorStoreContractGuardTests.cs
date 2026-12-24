using System.Text.RegularExpressions;
using Xunit;
using static Elsa.Architecture.Tests.RepoPaths;

namespace Elsa.Architecture.Tests;

/// <summary>
/// The storage contract of the actor engine names no database technology (ADR 0102), so that a provider that is not
/// relational can implement it. The contract lives in the Durable project, and the Hosting project adds how a host selects a store.
/// </summary>
public sealed partial class ActorStoreContractGuardTests
{
    private static readonly string[] Contract = ["essentials/src/ActorFoundation/BuiltIn/Durable", "essentials/src/ActorFoundation/BuiltIn/Hosting"];

    [Fact]
    public void Contract_NamesNoDatabaseTechnology()
    {
        var sources = Contract.Select(project => Path.Combine(RepoRoot, project))
            .SelectMany(project => Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(project, "*.csproj")))
            .Where(path => !IsBuildOutput(path)).ToArray();
        Assert.Contains(sources, path => Path.GetFileName(path) == "SharedStoreTransaction.cs");
        Assert.Contains(sources, path => Path.GetFileName(path) == "IEngineStore.cs");
        Assert.Contains(sources, path => Path.GetExtension(path) == ".csproj");

        var offenders = sources.Where(path => File.ReadLines(path).Any(NamesDatabaseTechnology))
            .Select(path => Path.GetRelativePath(RepoRoot, path)).Order(StringComparer.Ordinal).ToArray();

        Assert.True(offenders.Length == 0,
            "The actor engine's storage contract must not use ADO.NET, EF Core or a database driver. Move this into a provider:" +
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
