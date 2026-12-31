using System.Data.Common;
using Elsa.Primitives.Exceptions;
using Xunit;

namespace Elsa.Primitives.Tests.Exceptions;

public sealed class DatabaseFailuresTests
{
    [Fact]
    public void A_timeout_is_temporary_however_deep_it_is_wrapped() =>
        Assert.True(DatabaseFailures.IsTemporary(new InvalidOperationException("Wrapped.", new InvalidOperationException("Transient.", new TimeoutException()))));

    /// <summary>A slow call to another service ends as a cancelled operation with a timeout inside. It says nothing about the database.</summary>
    [Fact]
    public void A_timeout_within_a_cancelled_operation_is_not() =>
        Assert.False(DatabaseFailures.IsTemporary(new HttpRequestException("Slow.", new TaskCanceledException("Too slow.", new TimeoutException()))));

    [Fact]
    public void A_defect_is_not() => Assert.False(DatabaseFailures.IsTemporary(new InvalidOperationException("A defect.")));

    [Theory]
    [InlineData("25P03", true)]
    [InlineData("57P05", true)]
    [InlineData("25P04", false)]
    [InlineData("23505", false)]
    public void PostgreSQL_that_heard_nothing_is_temporary_and_a_transaction_that_takes_too_long_or_breaks_a_rule_is_not(string code, bool temporary) =>
        Assert.Equal(temporary, DatabaseFailures.IsTemporary(new PostgresException(code)));

    /// <summary>What Microsoft.Data.SqlClient throws when it gets no Microsoft Entra token.</summary>
    [Fact]
    public void SQL_Server_without_an_access_token_is_temporary() =>
        Assert.True(DatabaseFailures.IsTemporary(new SqlException(number: 0, severity: 11)));

    /// <summary>Named after the driver's type, by which the driver is known here.</summary>
    private sealed class SqlException(int number, byte severity) : DbException
    {
        public int Number => number;
        public byte Class => severity;
    }

    /// <summary>Named after the driver's type, by which the driver is known here.</summary>
    private sealed class PostgresException(string code) : DbException
    {
        public override string SqlState => code;
    }
}
