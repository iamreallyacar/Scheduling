using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TireScheduler.Api.Demo;
using TireScheduler.Api.Errors;

namespace TireScheduler.Api.Tests.Demo;

public sealed class DemoSandboxTests(PostgresFixture postgres)
{
    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    private SchedulerApiFactory CreateFactory(ManualTimeProvider clock, int idleMinutes = 20, int maxSessions = 50) =>
        new(
            postgres.NewDatabaseConnectionString(),
            clock: clock,
            plantTimeZone: "UTC",
            demoEnabled: true,
            replaceServices: services => services.Configure<DemoOptions>(opts =>
            {
                opts.IdleTimeoutMinutes = idleMinutes;
                opts.MaxSessions = maxSessions;
                opts.TimeZone = "UTC";
            }));

    [Fact]
    public async Task Idle_sandboxes_expire_after_configured_timeout()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero));
        await using SchedulerApiFactory factory = CreateFactory(clock, idleMinutes: 20);
        using HttpClient client = factory.NewCookieKeepingClient();

        await StartDemoSessionAsync(client, ct);

        clock.Advance(TimeSpan.FromMinutes(19));
        JsonElement activeStatus = await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
        Assert.True(activeStatus.GetProperty("active").GetBoolean());

        clock.Advance(TimeSpan.FromMinutes(21));
        JsonElement expiredStatus = await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
        Assert.False(expiredStatus.GetProperty("active").GetBoolean());
    }

    [Fact]
    public async Task Full_store_evicts_least_recently_used_sandbox()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero));
        await using SchedulerApiFactory factory = CreateFactory(clock, idleMinutes: 60, maxSessions: 2);
        using HttpClient first = factory.NewCookieKeepingClient();
        using HttpClient second = factory.NewCookieKeepingClient();
        using HttpClient third = factory.NewCookieKeepingClient();

        await StartDemoSessionAsync(first, ct);
        clock.Advance(TimeSpan.FromMinutes(1));
        await StartDemoSessionAsync(second, ct);

        // Touch the first sandbox so the second becomes least recently used.
        clock.Advance(TimeSpan.FromMinutes(1));
        JsonElement firstBefore = await first.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
        Assert.True(firstBefore.GetProperty("active").GetBoolean());

        clock.Advance(TimeSpan.FromMinutes(1));
        await StartDemoSessionAsync(third, ct);

        Assert.True((await first.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct)).GetProperty("active").GetBoolean());
        Assert.False((await second.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct)).GetProperty("active").GetBoolean());
        Assert.True((await third.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct)).GetProperty("active").GetBoolean());
    }

    [Fact]
    public async Task Reset_restores_fresh_state_without_affecting_other_sandboxes()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero));
        await using SchedulerApiFactory factory = CreateFactory(clock);
        using HttpClient alice = factory.NewCookieKeepingClient();
        using HttpClient bob = factory.NewCookieKeepingClient();

        await StartDemoSessionAsync(alice, ct);
        await StartDemoSessionAsync(bob, ct);

        HttpResponseMessage aliceCreate = await SendWithCsrfAsync(alice, HttpMethod.Post, "/api/v1/versions", new { name = "Alice Draft" }, ct);
        Assert.Equal(HttpStatusCode.Created, aliceCreate.StatusCode);

        HttpResponseMessage bobCreate = await SendWithCsrfAsync(bob, HttpMethod.Post, "/api/v1/versions", new { name = "Bob Draft" }, ct);
        Assert.Equal(HttpStatusCode.Created, bobCreate.StatusCode);

        HttpResponseMessage reset = await SendWithCsrfAsync(alice, HttpMethod.Post, "/api/v1/demo/reset", null, ct);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);

        JsonElement aliceVersions = await alice.GetFromJsonAsync<JsonElement>("/api/v1/versions", ct);
        JsonElement bobVersions = await bob.GetFromJsonAsync<JsonElement>("/api/v1/versions", ct);
        Assert.DoesNotContain(aliceVersions.EnumerateArray(), v => v.GetProperty("name").GetString() == "Alice Draft");
        Assert.Contains(bobVersions.EnumerateArray(), v => v.GetProperty("name").GetString() == "Bob Draft");
    }

    [Fact]
    public async Task Scenario_lifecycle_diff_and_publish_work_purely_in_memory()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero));
        await using SchedulerApiFactory factory = CreateFactory(clock);
        using HttpClient client = factory.NewCookieKeepingClient();

        await StartDemoSessionAsync(client, ct);

        HttpResponseMessage createRes = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/v1/versions", new { name = "What-If" }, ct);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        JsonElement draft = await createRes.Content.ReadFromJsonAsync<JsonElement>(ct);
        int draftId = draft.GetProperty("id").GetInt32();
        Assert.False(draft.GetProperty("isLive").GetBoolean());
        Assert.True(draft.GetProperty("actions").GetProperty("canRename").GetBoolean());
        Assert.True(draft.GetProperty("actions").GetProperty("canDelete").GetBoolean());

        HttpResponseMessage deleteLiveRes = await SendWithCsrfAsync(client, HttpMethod.Delete, "/api/v1/versions/live", null, ct);
        Assert.Equal(HttpStatusCode.Conflict, deleteLiveRes.StatusCode);
        JsonElement problem = await deleteLiveRes.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal(ProblemCodes.LiveVersionProtected, problem.GetProperty("code").GetString());

        JsonElement diff = await client.GetFromJsonAsync<JsonElement>($"/api/v1/versions/{draftId}/diff", ct);
        Assert.True(diff.GetProperty("canPublish").GetBoolean());
        Assert.Equal(0, diff.GetProperty("deltas").GetArrayLength());
        string fingerprint = diff.GetProperty("liveFingerprint").GetString()!;

        HttpResponseMessage publishRes = await SendWithCsrfAsync(
            client,
            HttpMethod.Post,
            $"/api/v1/versions/{draftId}/publish",
            new { liveFingerprint = fingerprint, deleteScenarioAfterPublish = true },
            ct);
        Assert.Equal(HttpStatusCode.OK, publishRes.StatusCode);
        JsonElement published = await publishRes.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.True(published.GetProperty("scenarioDeleted").GetBoolean());

        JsonElement dashboard = await client.GetFromJsonAsync<JsonElement>("/api/v1/versions/live/dashboard", ct);
        Assert.True(dashboard.GetProperty("unscheduledLotCount").GetInt32() > 0);
    }

    private static async Task StartDemoSessionAsync(HttpClient client, CancellationToken ct)
    {
        HttpResponseMessage res = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/v1/demo/session", null, ct);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    private static async Task<HttpResponseMessage> SendWithCsrfAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        CancellationToken ct)
    {
        JsonElement csrf = await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/antiforgery-token", ct);
        string header = csrf.GetProperty("headerName").GetString()!;
        string token = csrf.GetProperty("token").GetString()!;
        using HttpRequestMessage req = new(method, path);
        req.Headers.Add(header, token);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(req, ct);
    }
}
