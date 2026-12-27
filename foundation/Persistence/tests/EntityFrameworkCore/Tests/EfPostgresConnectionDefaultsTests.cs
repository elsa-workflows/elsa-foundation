using Elsa.Persistence.EntityFrameworkCore;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.Tests;

public sealed class EfPostgresConnectionDefaultsTests
{
    private const string Plain = "Host=db;Database=elsa;Username=elsa;Password=secret";

    [Fact]
    public void A_string_without_the_settings_gets_every_default()
    {
        var applied = EfPostgresConnectionDefaults.Apply(Plain, environmentOptions: null);
        Assert.StartsWith(Plain + ";", applied, StringComparison.Ordinal);
        Assert.Contains("Max Auto Prepare=256;", applied, StringComparison.Ordinal);
        Assert.Contains("Auto Prepare Min Usages=2;", applied, StringComparison.Ordinal);
        Assert.Contains("Minimum Pool Size=4;", applied, StringComparison.Ordinal);
        Assert.Contains("Options=-c jit=off;", applied, StringComparison.Ordinal);
    }

    [Fact]
    public void Server_options_are_left_to_PGOPTIONS_where_the_process_sets_it()
    {
        // Npgsql sends PGOPTIONS only when the string has no Options, so a default there would replace it.
        var applied = EfPostgresConnectionDefaults.Apply(Plain, "-c search_path=elsa");
        Assert.DoesNotContain("Options=", applied, StringComparison.Ordinal);
        Assert.Contains("Max Auto Prepare=256;", applied, StringComparison.Ordinal);
        Assert.Contains("Options=-c jit=off;", EfPostgresConnectionDefaults.Apply(Plain, ""), StringComparison.Ordinal);
        Assert.Contains("Options=-c jit=off;", EfPostgresConnectionDefaults.Apply(Plain, "  "), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Max Auto Prepare=0", "Max Auto Prepare=256")]
    [InlineData("Options=-c search_path=elsa", "jit=off")]
    [InlineData("maxautoprepare=10", "Max Auto Prepare=256")]
    [InlineData("MinPoolSize=1", "Minimum Pool Size=4")]
    [InlineData("Min Pool Size=0", "Minimum Pool Size=4")]
    [InlineData("AUTO PREPARE MIN USAGES=5", "Auto Prepare Min Usages=2")]
    public void A_setting_the_string_names_under_any_spelling_is_kept(string explicitSetting, string notAdded)
    {
        var applied = EfPostgresConnectionDefaults.Apply(Plain + ";" + explicitSetting);
        Assert.Contains(explicitSetting, applied, StringComparison.Ordinal);
        Assert.DoesNotContain(notAdded, applied, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Maximum Pool Size=2")]
    [InlineData("Max Pool Size=3")]
    [InlineData("MaxPoolSize=1")]
    [InlineData("Maximum Pool Size=20;Max Pool Size=2")]
    [InlineData("Maximum Pool Size=20;Max Pool Size=10;Maximum Pool Size=2")]
    [InlineData("Maximum Pool Size=100")]
    public void A_string_that_sets_its_pool_maximum_gets_no_minimum(string maximum)
    {
        var applied = EfPostgresConnectionDefaults.Apply(Plain + ";" + maximum);
        Assert.DoesNotContain("Minimum Pool Size", applied, StringComparison.Ordinal);
        Assert.Contains("Max Auto Prepare=256;", applied, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Host=db;Password=\"a;b\";Database=elsa")]
    [InlineData("Host=db;Database=elsa;")]
    [InlineData("Host=db; Database=elsa ;  ")]
    public void Quoted_values_and_trailing_separators_stay_valid(string connectionString)
    {
        var applied = EfPostgresConnectionDefaults.Apply(connectionString);
        var parsed = new System.Data.Common.DbConnectionStringBuilder { ConnectionString = applied };
        Assert.Equal("256", parsed["Max Auto Prepare"]);
        Assert.Equal("elsa", parsed["Database"]?.ToString()?.Trim());
        if (connectionString.Contains("Password", StringComparison.Ordinal)) Assert.Equal("a;b", parsed["Password"]);
    }

    [Fact]
    public void Applying_twice_gives_the_same_string_and_a_complete_string_is_unchanged()
    {
        var once = EfPostgresConnectionDefaults.Apply(Plain);
        Assert.Equal(once, EfPostgresConnectionDefaults.Apply(once));
        var complete = Plain + ";Max Auto Prepare=8;Auto Prepare Min Usages=3;Minimum Pool Size=0;Options=-c jit=on";
        Assert.Same(complete, EfPostgresConnectionDefaults.Apply(complete));
    }
}
