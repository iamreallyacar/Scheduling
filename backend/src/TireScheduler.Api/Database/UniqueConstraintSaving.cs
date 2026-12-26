using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using TireScheduler.Api.Errors;

namespace TireScheduler.Api.Database;

public static class UniqueConstraintSaving
{
    // Saves and lets the database decide uniqueness, so two requests at the same moment cannot
    // both save the same value. A broken unique index becomes 409 conflict.duplicate naming the
    // field. `fieldByIndexName` maps each unique index of the saved tables to its field.
    public static async Task SaveChangesRejectingDuplicatesAsync(
        this DbContext context,
        IReadOnlyDictionary<string, string> fieldByIndexName,
        CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
            when (TryResolveDuplicateField(context, exception, fieldByIndexName, out string? field))
        {
            throw ApiProblemException.Duplicate(field, $"Another item already uses this {field}.");
        }
    }

    private static bool TryResolveDuplicateField(
        DbContext context,
        DbUpdateException exception,
        IReadOnlyDictionary<string, string> fieldByIndexName,
        out string field)
    {
        if (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: string indexName }
            && fieldByIndexName.TryGetValue(indexName, out string? pgField))
        {
            field = pgField;
            return true;
        }

        if (exception.InnerException is SqliteException { SqliteErrorCode: 19 } sqliteEx)
        {
            // SQLite error format: "SQLite Error 19: 'UNIQUE constraint failed: Table.Column'."
            string message = sqliteEx.Message;
            foreach (IEntityType entityType in context.Model.GetEntityTypes())
            {
                string? tableName = entityType.GetTableName();
                if (tableName is null)
                {
                    continue;
                }

                foreach (IIndex index in entityType.GetIndexes())
                {
                    string? dbIndexName = index.GetDatabaseName();
                    if (dbIndexName is null || !fieldByIndexName.TryGetValue(dbIndexName, out string? mappedField))
                    {
                        continue;
                    }

                    bool allColumnsMentioned = index.Properties.All(p =>
                        message.Contains($"{tableName}.{p.GetColumnName()}", StringComparison.OrdinalIgnoreCase));
                    if (allColumnsMentioned)
                    {
                        field = mappedField;
                        return true;
                    }
                }
            }
        }

        field = string.Empty;
        return false;
    }
}
