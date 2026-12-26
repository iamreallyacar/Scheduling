using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace TireScheduler.Api.Database;

public static class DatabaseServiceCollectionExtensions
{
    public static IServiceCollection AddSchedulerDatabase(this IServiceCollection services)
    {
        services.AddOptions<DatabaseOptions>()
            .Configure<IConfiguration>((options, configuration) =>
                options.ConnectionString = configuration.GetConnectionString(DatabaseOptions.ConnectionStringName) ?? string.Empty)
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.ConnectionString),
                $"Missing setting ConnectionStrings:{DatabaseOptions.ConnectionStringName} "
                + $"(environment variable ConnectionStrings__{DatabaseOptions.ConnectionStringName}).")
            // Checked when the host starts, so a missing setting stops startup instead of the first request.
            .ValidateOnStart();

        services.AddSingleton(serviceProvider =>
            NpgsqlDataSource.Create(serviceProvider.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString));
        // One connection per request, shared by every module context, so one transaction can
        // span modules. Demo requests bind an in-memory SQLite connection on SchedulerDatabaseSession.
        services.AddScoped<SchedulerDatabaseSession>();
        services.AddScoped(serviceProvider => serviceProvider.GetRequiredService<SchedulerDatabaseSession>().GetNpgsqlConnection());
        services.AddScoped<RequestTransaction>();

        return services;
    }

    // Each module keeps its tables and its migration history in its own schema.
    public static IServiceCollection AddModuleDbContext<TContext>(this IServiceCollection services, string schema)
        where TContext : DbContext
    {
        services.AddDbContext<TContext>((serviceProvider, options) =>
        {
            SchedulerDatabaseSession session = serviceProvider.GetRequiredService<SchedulerDatabaseSession>();
            if (session.SqliteConnection is { } sqliteConnection)
            {
                options.UseSqlite(sqliteConnection);
            }
            else
            {
                options.UseNpgsql(
                    session.GetNpgsqlConnection(),
                    npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", schema));
            }
        });
        services.AddScoped<IStartupStep, MigrateDatabaseStep<TContext>>();
        return services;
    }
}
