using Npgsql;

namespace Elsa.Endurance.Cluster;

internal static class NpgsqlDataSourceExtensions
{
    /// <returns>The rows, or null when PostgreSQL is down because of a fault.</returns>
    public static async Task<List<T>?> ReadAsync<T>(this NpgsqlDataSource database, string sql, Func<NpgsqlDataReader, T> map, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        try
        {
            await using var command = database.CreateCommand(sql);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var rows = new List<T>();
            while (await reader.ReadAsync(cancellationToken)) rows.Add(map(reader));
            return rows;
        }
        catch (NpgsqlException) { return null; }
    }
}
