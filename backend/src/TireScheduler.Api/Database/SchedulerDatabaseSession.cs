using Microsoft.Data.Sqlite;
using Npgsql;

namespace TireScheduler.Api.Database;

// Holds the database connection for the current request scope: PostgreSQL by default,
// or a demo sandbox's in-memory SQLite connection when bound by Demo middleware.
public sealed class SchedulerDatabaseSession(NpgsqlDataSource dataSource) : IDisposable, IAsyncDisposable
{
    private NpgsqlConnection? _npgsqlConnection;

    public SqliteConnection? SqliteConnection { get; private set; }

    public bool IsSqlite => SqliteConnection is not null;

    public void UseSqlite(SqliteConnection connection)
    {
        SqliteConnection = connection;
    }

    public NpgsqlConnection GetNpgsqlConnection() =>
        _npgsqlConnection ??= dataSource.CreateConnection();

    public void Dispose()
    {
        _npgsqlConnection?.Dispose();
        _npgsqlConnection = null;
    }

    public async ValueTask DisposeAsync()
    {
        if (_npgsqlConnection is not null)
        {
            await _npgsqlConnection.DisposeAsync();
            _npgsqlConnection = null;
        }
    }
}
