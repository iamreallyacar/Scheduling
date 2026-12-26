using System.Net;
using Microsoft.Extensions.Options;
using Npgsql;
using TireScheduler.Api.Health;

namespace TireScheduler.Api.Tests;

public sealed class HealthEndpointTests(SchedulerApiFixture api, PostgresFixture postgres) : IClassFixture<SchedulerApiFixture>
{
    [Theory]
    [InlineData(HealthEndpoints.LivePath)]
    [InlineData(HealthEndpoints.ReadyPath)]
    public async Task AC_138_health_endpoint_answers_ok_without_a_session_over_plain_http(string path)
    {
        // The default test client uses http, as a health probe inside the hosting platform does.
        using HttpClient client = api.Factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Ready_check_returns_service_unavailable_when_the_database_is_unreachable()
    {
        string connectionString = postgres.NewDatabaseConnectionString();
        await using SchedulerApiFactory factory = new(connectionString);
        using HttpClient client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri(HealthEndpoints.ReadyPath, UriKind.Relative), TestContext.Current.CancellationToken)).StatusCode);

        // Drop the backing database so the live readiness probe cannot connect.
        NpgsqlConnectionStringBuilder target = new(connectionString);
        string dbName = target.Database!;
        NpgsqlConnectionStringBuilder adminBuilder = new(connectionString) { Database = "postgres", Pooling = false };
        await using (NpgsqlConnection adminConn = new(adminBuilder.ConnectionString))
        {
            await adminConn.OpenAsync(TestContext.Current.CancellationToken);
            await using NpgsqlCommand drop = new($"DROP DATABASE \"{dbName}\" WITH (FORCE)", adminConn);
            await drop.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        HttpResponseMessage readyAfterDrop = await client.GetAsync(new Uri(HealthEndpoints.ReadyPath, UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, readyAfterDrop.StatusCode);
    }

    [Fact]
    public async Task Startup_fails_naming_the_setting_when_the_connection_string_is_missing()
    {
        await using SchedulerApiFactory factory = new(connectionString: null);

        OptionsValidationException exception = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());

        Assert.Contains("ConnectionStrings:Scheduler", exception.Message, StringComparison.Ordinal);
    }
}
