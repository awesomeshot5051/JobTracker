using System.Globalization;
using System.Text;
using MySql.Data.MySqlClient;

namespace JobTracker.Tests.Infrastructure;

/// <summary>
/// Reads and writes the test database directly, the way someone with access to the database server would. The
/// privacy tests use it to look at exactly what is stored, with none of the application's decryption in between.
/// </summary>
public static class RawDb
{
    public static async Task<List<object?[]>> QueryAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var rows = new List<object?[]>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = await reader.IsDBNullAsync(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }

    public static async Task<string?> ScalarStringAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        var value = (await QueryAsync(connectionString, sql, parameters)).SingleOrDefault()?[0];
        return value is null ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    public static async Task<int> ExecuteAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Every value of every column of every table, as one text. If a sentence a user typed is anywhere in the database,
    /// in any table, it is in here. Binary columns are included as text and as hex.
    /// </summary>
    public static async Task<string> DumpEverythingAsync(string connectionString)
    {
        var tables = (await QueryAsync(connectionString,
            "SELECT table_name FROM information_schema.tables WHERE table_schema = DATABASE() AND table_type = 'BASE TABLE'"))
            .Select(r => Convert.ToString(r[0], CultureInfo.InvariantCulture)!).ToList();
        var dump = new StringBuilder();
        foreach (var table in tables)
        {
            foreach (var row in await QueryAsync(connectionString, $"SELECT * FROM `{table}`"))
            {
                foreach (var value in row)
                {
                    switch (value)
                    {
                        case byte[] bytes:
                            dump.Append(Encoding.UTF8.GetString(bytes)).Append(' ').Append(Convert.ToHexString(bytes)).Append(' ').Append(Convert.ToBase64String(bytes)).Append('\n');
                            break;
                        case null:
                            break;
                        default:
                            dump.Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append('\n');
                            break;
                    }
                }
            }
        }

        return dump.ToString();
    }
}
