using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TireScheduler.Api.Demo;

namespace TireScheduler.Api.Tests.Demo;

public sealed class DemoEventDirectorTests(PostgresFixture postgres)
{
    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    private SchedulerApiFactory CreateFactory(ManualTimeProvider clock) =>
        new(
            postgres.NewDatabaseConnectionString(),
            clock: clock,
            plantTimeZone: "UTC",
            demoEnabled: true,
            replaceServices: services => services.Configure<DemoOptions>(opts =>
            {
                opts.IdleTimeoutMinutes = 60;
                opts.MaxSessions = 50;
                opts.TimeZone = "UTC";
            }));

    [Fact]
    public async Task Event_director_injects_rush_order_with_preview_and_commits_it()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 28, 5, 30, 0, TimeSpan.Zero));
        await using SchedulerApiFactory factory = CreateFactory(clock);
        using HttpClient client = factory.NewCookieKeepingClient();

        await StartDemoSessionAsync(client, ct);
        await UpdateClockAsync(client, new { speed = "Fast" }, ct);

        // Advance past the initial 20 virtual minute delay (4 real seconds at 300x).
        clock.Advance(TimeSpan.FromSeconds(5));
        JsonElement statusInjected = await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
        JsonElement events1 = statusInjected.GetProperty("demoEvents");
        Assert.Equal(JsonValueKind.Object, events1.GetProperty("pendingRushOrder").ValueKind);
        Assert.True(events1.GetProperty("pendingRushOrder").GetProperty("lots").GetArrayLength() > 0);
        Assert.Contains(events1.GetProperty("events").EnumerateArray(), e => e.GetProperty("type").GetString() == "RushOrderInjected");
        int rushOrderId = events1.GetProperty("pendingRushOrder").GetProperty("orderId").GetInt32();

        // Advance past the rush preview window so it commits onto the live schedule.
        clock.Advance(TimeSpan.FromSeconds(5));
        JsonElement statusCommitted = await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
        JsonElement events2 = statusCommitted.GetProperty("demoEvents");
        Assert.Equal(JsonValueKind.Null, events2.GetProperty("pendingRushOrder").ValueKind);
        Assert.Contains(
            events2.GetProperty("events").EnumerateArray(),
            e => e.GetProperty("type").GetString() == "RushOrderCommitted" && e.GetProperty("orderId").GetInt32() == rushOrderId);

        // Every live lot of the rush order should now be placed without violating R1-R8.
        JsonElement conflicts = await client.GetFromJsonAsync<JsonElement>("/api/v1/versions/live/conflicts", ct);
        Assert.Equal(0, conflicts.GetArrayLength());
    }

    [Fact]
    public async Task Breakdown_in_interactive_mode_pauses_clock_and_auto_reschedule_clears_r3_conflicts()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 28, 5, 30, 0, TimeSpan.Zero));
        await using SchedulerApiFactory factory = CreateFactory(clock);
        using HttpClient client = factory.NewCookieKeepingClient();

        await StartDemoSessionAsync(client, ct);
        await UpdateClockAsync(client, new { speed = "Fast", autoPilot = false }, ct);

        JsonElement status = default;
        bool hasConflict = false;
        for (int i = 0; i < 40; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            status = await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
            if (status.GetProperty("demoEvents").GetProperty("pendingConflict").ValueKind == JsonValueKind.Object)
            {
                hasConflict = true;
                break;
            }
        }

        Assert.True(hasConflict);
        JsonElement pending = status.GetProperty("demoEvents").GetProperty("pendingConflict");
        Assert.False(pending.GetProperty("autoPilotResolving").GetBoolean());
        Assert.True(status.GetProperty("clock").GetProperty("eventPaused").GetBoolean());
        Assert.False(status.GetProperty("clock").GetProperty("isRunning").GetBoolean());
        Assert.Contains(
            status.GetProperty("demoEvents").GetProperty("events").EnumerateArray(),
            e => e.GetProperty("type").GetString() == "MachineBreakdown" && e.GetProperty("conflictCount").GetInt32() > 0);

        // Auto-reschedule runs bounded greedy EarliestSlotSearch and resumes playback.
        HttpResponseMessage autoRes = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/v1/demo/conflicts/auto-reschedule", null, ct);
        Assert.Equal(HttpStatusCode.OK, autoRes.StatusCode);
        JsonElement afterStatus = await autoRes.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal(JsonValueKind.Null, afterStatus.GetProperty("demoEvents").GetProperty("pendingConflict").ValueKind);
        Assert.False(afterStatus.GetProperty("clock").GetProperty("eventPaused").GetBoolean());
        Assert.True(afterStatus.GetProperty("clock").GetProperty("isRunning").GetBoolean());
        Assert.Contains(
            afterStatus.GetProperty("demoEvents").GetProperty("events").EnumerateArray(),
            e => e.GetProperty("type").GetString() == "AutoRescheduled");

        JsonElement conflicts = await client.GetFromJsonAsync<JsonElement>("/api/v1/versions/live/conflicts", ct);
        Assert.DoesNotContain(
            conflicts.EnumerateArray(),
            c => c.GetProperty("violations").EnumerateArray().Any(v => v.GetProperty("rule").GetString() == "R3"));
    }

    [Fact]
    public async Task Breakdown_in_autopilot_mode_highlights_then_auto_reschedules_and_continues()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 28, 5, 30, 0, TimeSpan.Zero));
        await using SchedulerApiFactory factory = CreateFactory(clock);
        using HttpClient client = factory.NewCookieKeepingClient();

        await StartDemoSessionAsync(client, ct);
        await UpdateClockAsync(client, new { speed = "Fast", autoPilot = true }, ct);

        bool sawAutoPilotHighlight = false;
        bool sawAutoRescheduled = false;
        JsonElement lastStatus = default;
        for (int i = 0; i < 60; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(2));
            lastStatus = await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
            JsonElement demoEvents = lastStatus.GetProperty("demoEvents");

            if (demoEvents.GetProperty("pendingConflict").ValueKind == JsonValueKind.Object
                && demoEvents.GetProperty("pendingConflict").GetProperty("autoPilotResolving").GetBoolean())
            {
                sawAutoPilotHighlight = true;
            }

            if (demoEvents.GetProperty("events").EnumerateArray().Any(e => e.GetProperty("type").GetString() == "AutoRescheduled"))
            {
                sawAutoRescheduled = true;
                break;
            }
        }

        Assert.True(sawAutoPilotHighlight);
        Assert.True(sawAutoRescheduled);
        Assert.False(lastStatus.GetProperty("clock").GetProperty("eventPaused").GetBoolean());
        Assert.True(lastStatus.GetProperty("clock").GetProperty("isRunning").GetBoolean());
    }

    [Fact]
    public async Task Same_seed_produces_identical_event_sequence()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        async Task<List<(string Type, string Title, int ConflictCount)>> RunSessionAsync()
        {
            ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 28, 5, 30, 0, TimeSpan.Zero));
            await using SchedulerApiFactory factory = CreateFactory(clock);
            using HttpClient client = factory.NewCookieKeepingClient();

            await StartDemoSessionAsync(client, ct);
            await UpdateClockAsync(client, new { speed = "Fast", autoPilot = true }, ct);

            JsonElement status = default;
            for (int i = 0; i < 40; i++)
            {
                clock.Advance(TimeSpan.FromSeconds(4));
                status = await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
            }

            return [.. status.GetProperty("demoEvents").GetProperty("events").EnumerateArray()
                .Select(e => (e.GetProperty("type").GetString()!, e.GetProperty("title").GetString()!, e.GetProperty("conflictCount").GetInt32()))];
        }

        List<(string Type, string Title, int ConflictCount)> a = await RunSessionAsync();
        List<(string Type, string Title, int ConflictCount)> b = await RunSessionAsync();
        Assert.NotEmpty(a);
        Assert.Equal(a, b);
    }

    private static async Task StartDemoSessionAsync(HttpClient client, CancellationToken ct)
    {
        HttpResponseMessage res = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/v1/demo/session", null, ct);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    private static async Task UpdateClockAsync(HttpClient client, object body, CancellationToken ct)
    {
        HttpResponseMessage res = await SendWithCsrfAsync(client, HttpMethod.Put, "/api/v1/demo/clock", body, ct);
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
