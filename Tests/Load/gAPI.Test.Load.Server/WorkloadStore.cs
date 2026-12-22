using Npgsql;

namespace gAPI.Test.Load.Server;

internal sealed class WorkloadStore(NpgsqlDataSource database) : IAsyncDisposable
{
    public async Task InitializeAsync(CancellationToken ct)
    {
        await using var command = database.CreateCommand("""
            CREATE TABLE IF NOT EXISTS load_test_activity (
                id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                user_id text NOT NULL,
                payload text NOT NULL
            );
            CREATE INDEX IF NOT EXISTS load_test_activity_recent_idx ON load_test_activity(user_id, id DESC);
            """);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<string[]> ReadAsync(string userId, CancellationToken ct)
    {
        await using var command = database.CreateCommand(
            "SELECT payload FROM load_test_activity WHERE user_id = $1 ORDER BY id DESC LIMIT 8");
        command.Parameters.Add(new NpgsqlParameter { Value = userId });
        await using var reader = await command.ExecuteReaderAsync(ct);
        var items = new List<string>(8);
        while (await reader.ReadAsync(ct))
            items.Add(reader.GetString(0));
        return items.ToArray();
    }

    public async Task WriteAsync(string userId, string payload, CancellationToken ct)
    {
        await using var command = database.CreateCommand(
            "INSERT INTO load_test_activity(user_id, payload) VALUES ($1, $2)");
        command.Parameters.Add(new NpgsqlParameter { Value = userId });
        command.Parameters.Add(new NpgsqlParameter { Value = payload });
        await command.ExecuteNonQueryAsync(ct);
    }

    public ValueTask DisposeAsync() => database.DisposeAsync();
}
