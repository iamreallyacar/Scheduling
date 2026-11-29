using System.Net;

namespace TireScheduler.Api.Tests;

// The built image serves the SPA from wwwroot on the API's origin (DEC-71). The web root is a
// throwaway folder with the files a frontend build puts there, so these tests need no build.
public sealed class SpaFallbackTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly string webRoot = Path.Combine(Path.GetTempPath(), $"tire-scheduler-web-root-{Guid.NewGuid():N}");
    private SchedulerApiFactory? factory;

    private SchedulerApiFactory Factory => factory ??= new SchedulerApiFactory(postgres.NewDatabaseConnectionString(), webRootPath: webRoot);

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(webRoot);
        await File.WriteAllTextAsync(Path.Combine(webRoot, "index.html"), "<!doctype html><title>app shell</title>");
        await File.WriteAllTextAsync(Path.Combine(webRoot, "app-asset.js"), "console.log('asset');");
    }

    public async ValueTask DisposeAsync()
    {
        if (factory is not null)
        {
            await factory.DisposeAsync();
        }

        Directory.Delete(webRoot, recursive: true);
    }

    [Fact]
    public async Task Client_route_answers_the_app_shell_without_a_session()
    {
        using HttpClient client = Factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/orders/12", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("app shell", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Built_asset_is_served_without_a_session()
    {
        using HttpClient client = Factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/app-asset.js", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("console.log('asset');", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Unknown_api_route_answers_not_found_and_not_the_app_shell()
    {
        using HttpClient client = Factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/v1/unknown", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("app shell", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }
}