using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TireScheduler.Api.Demo;

namespace TireScheduler.Api.Tests.Demo;

public sealed class DemoVirtualClockTests(PostgresFixture postgres)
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
    public async Task Clock_speeds_and_interaction_pause_advance_virtual_time_accurately()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        DateTimeOffset t0 = new(2026, 12, 28, 5, 30, 0, TimeSpan.Zero);
        ManualTimeProvider clock = new(t0);
        await using SchedulerApiFactory factory = CreateFactory(clock);
        using HttpClient client = factory.NewCookieKeepingClient();

        JsonElement initial = await StartDemoSessionAsync(client, ct);
        Assert.Equal("RealTime", initial.GetProperty("clock").GetProperty("speed").GetString());
        Assert.Equal(t0, initial.GetProperty("clock").GetProperty("virtualNow").GetDateTimeOffset());

        // 1x: 10 real seconds = 10 virtual seconds
        clock.Advance(TimeSpan.FromSeconds(10));
        JsonElement s1 = await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
        DateTimeOffset v1 = s1.GetProperty("clock").GetProperty("virtualNow").GetDateTimeOffset();
        Assert.Equal(t0.AddSeconds(10), v1);

        // Fast (300x): 10 real seconds = 50 virtual minutes
        await UpdateClockAsync(client, new { speed = "Fast" }, ct);
        clock.Advance(TimeSpan.FromSeconds(10));
        JsonElement s2 = await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
        DateTimeOffset v2 = s2.GetProperty("clock").GetProperty("virtualNow").GetDateTimeOffset();
        Assert.Equal(v1.AddMinutes(50), v2);

        // Interaction pause freezes virtual time even while speed is Fast
        JsonElement pausedStatus = await UpdateClockAsync(client, new { interactionPaused = true }, ct);
        Assert.False(pausedStatus.GetProperty("clock").GetProperty("isRunning").GetBoolean());
        Assert.Equal(0, pausedStatus.GetProperty("clock").GetProperty("speedMultiplier").GetInt32());
        clock.Advance(TimeSpan.FromMinutes(2));
        JsonElement s3 = await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
        DateTimeOffset v3 = s3.GetProperty("clock").GetProperty("virtualNow").GetDateTimeOffset();
        Assert.Equal(v2, v3);

        // Clearing interaction pause resumes Fast seamlessly
        JsonElement resumedStatus = await UpdateClockAsync(client, new { interactionPaused = false }, ct);
        Assert.True(resumedStatus.GetProperty("clock").GetProperty("isRunning").GetBoolean());
        Assert.Equal(300, resumedStatus.GetProperty("clock").GetProperty("speedMultiplier").GetInt32());
        clock.Advance(TimeSpan.FromSeconds(10));
        JsonElement s4 = await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
        DateTimeOffset v4 = s4.GetProperty("clock").GetProperty("virtualNow").GetDateTimeOffset();
        Assert.Equal(v3.AddMinutes(50), v4);

        // Paused: virtual time does not advance
        await UpdateClockAsync(client, new { speed = "Paused" }, ct);
        clock.Advance(TimeSpan.FromMinutes(5));
        JsonElement s5 = await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
        Assert.Equal(v4, s5.GetProperty("clock").GetProperty("virtualNow").GetDateTimeOffset());
    }

    [Fact]
    public async Task Live_progression_starts_and_completes_lots_and_updates_machine_and_order_statuses()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 28, 5, 30, 0, TimeSpan.Zero));
        await using SchedulerApiFactory factory = CreateFactory(clock);
        using HttpClient client = factory.NewCookieKeepingClient();

        await StartDemoSessionAsync(client, ct);
        (int lotId, int resourceId, int orderId, DateTimeOffset plannedStart, DateTimeOffset plannedEnd) =
            await GetFirstPlacementAsync(client, "2026-12-28", "2027-01-05", ct);

        // Before PlannedStart (05:30 < 06:00): machine Idle
        JsonElement machineBefore = await client.GetFromJsonAsync<JsonElement>($"/api/v1/resources/{resourceId}", ct);
        Assert.Equal("Idle", machineBefore.GetProperty("status").GetString());

        // Advance to 06:15 (inside first lot's span) using Fast (300x: 9 real seconds = 45 virtual minutes)
        await UpdateClockAsync(client, new { speed = "Fast" }, ct);
        clock.Advance(TimeSpan.FromSeconds(9));
        JsonElement midStatus = await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 6, 15, 0, TimeSpan.Zero), midStatus.GetProperty("clock").GetProperty("virtualNow").GetDateTimeOffset());

        JsonElement machineRunning = await client.GetFromJsonAsync<JsonElement>($"/api/v1/resources/{resourceId}", ct);
        Assert.Equal("Running", machineRunning.GetProperty("status").GetString());

        // Started lot is R8-immutable
        HttpResponseMessage moveStarted = await SendWithCsrfAsync(
            client,
            HttpMethod.Put,
            $"/api/v1/versions/live/lots/{lotId}/placement",
            new { resourceId, plannedStart = plannedStart.AddHours(1) },
            ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, moveStarted.StatusCode);
        JsonElement problem = await moveStarted.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Contains(problem.GetProperty("violations").EnumerateArray(), v => v.GetProperty("rule").GetString() == "R8");

        // Advance past PlannedEnd using TimeLapse + autoPilot so any breakdown doesn't stall the clock
        await UpdateClockAsync(client, new { speed = "TimeLapse", autoPilot = true }, ct);
        TimeSpan remainingToEnd = plannedEnd - new DateTimeOffset(2026, 12, 28, 6, 15, 0, TimeSpan.Zero);
        clock.Advance(TimeSpan.FromSeconds(Math.Ceiling(remainingToEnd.TotalHours) + 1));
        await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);

        JsonElement orderDetail = await client.GetFromJsonAsync<JsonElement>($"/api/v1/orders/{orderId}", ct);
        JsonElement lotJson = FindLotInOrder(orderDetail, lotId);
        Assert.Equal("Completed", lotJson.GetProperty("status").GetString());
        Assert.Equal(plannedEnd, lotJson.GetProperty("actualEnd").GetDateTimeOffset());
    }

    [Fact]
    public async Task Planned_maintenance_and_breakdowns_activate_and_clear_on_schedule()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 28, 5, 30, 0, TimeSpan.Zero));
        await using SchedulerApiFactory factory = CreateFactory(clock);
        using HttpClient client = factory.NewCookieKeepingClient();

        await StartDemoSessionAsync(client, ct);
        JsonElement resources = await client.GetFromJsonAsync<JsonElement>("/api/v1/resources", ct);
        int inspectionId = resources.EnumerateArray().First(r => r.GetProperty("name").GetString() == "Inspection 1").GetProperty("id").GetInt32();
        int press2Id = resources.EnumerateArray().First(r => r.GetProperty("name").GetString() == "Press 2").GetProperty("id").GetInt32();

        // Add a bounded breakdown on Inspection 1: 2026-12-28 07:00 -> 08:00 UTC
        HttpResponseMessage createBd = await SendWithCsrfAsync(
            client,
            HttpMethod.Post,
            $"/api/v1/resources/{inspectionId}/unavailabilities",
            new
            {
                kind = "Breakdown",
                start = new DateTimeOffset(2026, 12, 28, 7, 0, 0, TimeSpan.Zero),
                end = new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero),
                reason = "Sensor fault",
            },
            ct);
        Assert.Equal(HttpStatusCode.Created, createBd.StatusCode);

        await UpdateClockAsync(client, new { speed = "TimeLapse", autoPilot = true }, ct);

        // Advance 2 hours -> 07:30 UTC: Inspection 1 is Down and appears in Dashboard.DownMachines
        clock.Advance(TimeSpan.FromSeconds(2));
        JsonElement inspDown = await client.GetFromJsonAsync<JsonElement>($"/api/v1/resources/{inspectionId}", ct);
        Assert.Equal("Down", inspDown.GetProperty("status").GetString());
        JsonElement dashDown = await client.GetFromJsonAsync<JsonElement>("/api/v1/versions/live/dashboard", ct);
        Assert.Contains(dashDown.GetProperty("downMachines").EnumerateArray(), m => m.GetProperty("id").GetInt32() == inspectionId);

        // Advance 1 more hour -> 08:30 UTC: breakdown cleared
        clock.Advance(TimeSpan.FromSeconds(1));
        JsonElement inspCleared = await client.GetFromJsonAsync<JsonElement>($"/api/v1/resources/{inspectionId}", ct);
        Assert.NotEqual("Down", inspCleared.GetProperty("status").GetString());

        // Advance to planned maintenance window on Press 2 (2026-12-29 09:00 UTC = +24.5h)
        clock.Advance(TimeSpan.FromSeconds(25));
        JsonElement pressMaint = await client.GetFromJsonAsync<JsonElement>($"/api/v1/resources/{press2Id}", ct);
        Assert.Equal("Maintenance", pressMaint.GetProperty("status").GetString());

        // Advance past planned maintenance end (+4h)
        clock.Advance(TimeSpan.FromSeconds(4));
        JsonElement pressAfter = await client.GetFromJsonAsync<JsonElement>($"/api/v1/resources/{press2Id}", ct);
        Assert.NotEqual("Maintenance", pressAfter.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Conflicted_unstarted_lot_does_not_auto_start()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 28, 5, 30, 0, TimeSpan.Zero));
        await using SchedulerApiFactory factory = CreateFactory(clock);
        using HttpClient client = factory.NewCookieKeepingClient();

        await StartDemoSessionAsync(client, ct);
        (int lotId, int resourceId, int orderId, DateTimeOffset plannedStart, DateTimeOffset plannedEnd) =
            await GetFirstPlacementAsync(client, "2026-12-28", "2027-01-05", ct);

        HttpResponseMessage createBd = await SendWithCsrfAsync(
            client,
            HttpMethod.Post,
            $"/api/v1/resources/{resourceId}/unavailabilities",
            new
            {
                kind = "Breakdown",
                start = plannedStart,
                end = plannedEnd,
                reason = "Emergency stop",
            },
            ct);
        Assert.Equal(HttpStatusCode.Created, createBd.StatusCode);

        await UpdateClockAsync(client, new { speed = "TimeLapse" }, ct);
        clock.Advance(TimeSpan.FromSeconds(2)); // 07:30 UTC (past plannedStart)
        await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);

        JsonElement orderDetail = await client.GetFromJsonAsync<JsonElement>($"/api/v1/orders/{orderId}", ct);
        JsonElement lotJson = FindLotInOrder(orderDetail, lotId);
        Assert.Equal("Scheduled", lotJson.GetProperty("status").GetString());
    }

    [Theory]
    [InlineData(42)]
    [InlineData(1337)]
    public async Task Deterministic_seed_state_machine_preserves_invariants_and_never_produces_future_timestamps(int seed)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        Random rng = new(seed);
        ManualTimeProvider clock = new(new DateTimeOffset(2026, 12, 28, 5, 30, 0, TimeSpan.Zero));
        await using SchedulerApiFactory factory = CreateFactory(clock);
        using HttpClient client = factory.NewCookieKeepingClient();

        await StartDemoSessionAsync(client, ct);
        await UpdateClockAsync(client, new { autoPilot = true }, ct);

        string[] speeds = ["Paused", "RealTime", "Fast", "TimeLapse"];
        DateTimeOffset prevVirtualNow = clock.GetUtcNow();

        for (int step = 0; step < 30; step++)
        {
            int action = rng.Next(100);
            if (action < 25)
            {
                await UpdateClockAsync(client, new { speed = speeds[rng.Next(speeds.Length)] }, ct);
            }
            else if (action < 40)
            {
                await UpdateClockAsync(client, new { interactionPaused = rng.Next(2) == 0 }, ct);
            }
            else if (action < 80)
            {
                clock.Advance(TimeSpan.FromSeconds(rng.Next(1, 20)));
            }
            else
            {
                JsonElement unscheduled = await client.GetFromJsonAsync<JsonElement>("/api/v1/versions/live/unscheduled-lots", ct);
                if (unscheduled.GetArrayLength() > 0)
                {
                    int targetLotId = unscheduled[rng.Next(unscheduled.GetArrayLength())].GetProperty("id").GetInt32();
                    HttpResponseMessage slotRes = await client.GetAsync($"/api/v1/versions/live/lots/{targetLotId}/earliest-slot", ct);
                    if (slotRes.IsSuccessStatusCode)
                    {
                        JsonElement slot = await slotRes.Content.ReadFromJsonAsync<JsonElement>(ct);
                        await SendWithCsrfAsync(
                            client,
                            HttpMethod.Put,
                            $"/api/v1/versions/live/lots/{targetLotId}/placement",
                            new
                            {
                                resourceId = slot.GetProperty("resource").GetProperty("id").GetInt32(),
                                plannedStart = slot.GetProperty("plannedStart").GetDateTimeOffset(),
                            },
                            ct);
                    }
                }
            }

            JsonElement status = await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
            DateTimeOffset virtualNow = status.GetProperty("clock").GetProperty("virtualNow").GetDateTimeOffset();
            Assert.True(virtualNow >= prevVirtualNow);
            prevVirtualNow = virtualNow;
        }

        // Verify no order has actualStart/actualEnd in the future relative to virtualNow.
        JsonElement finalStatus = await client.GetFromJsonAsync<JsonElement>("/api/v1/demo/status", ct);
        DateTimeOffset finalVirtualNow = finalStatus.GetProperty("clock").GetProperty("virtualNow").GetDateTimeOffset();
        JsonElement ordersPage = await client.GetFromJsonAsync<JsonElement>("/api/v1/orders?pageSize=200", ct);
        foreach (JsonElement item in ordersPage.GetProperty("items").EnumerateArray())
        {
            int orderId = item.GetProperty("id").GetInt32();
            JsonElement detail = await client.GetFromJsonAsync<JsonElement>($"/api/v1/orders/{orderId}", ct);
            foreach (JsonElement op in detail.GetProperty("operations").EnumerateArray())
            {
                foreach (JsonElement lot in op.GetProperty("lots").EnumerateArray())
                {
                    if (lot.TryGetProperty("actualStart", out JsonElement aStart) && aStart.ValueKind == JsonValueKind.String)
                    {
                        Assert.True(aStart.GetDateTimeOffset() <= finalVirtualNow);
                    }

                    if (lot.TryGetProperty("actualEnd", out JsonElement aEnd) && aEnd.ValueKind == JsonValueKind.String)
                    {
                        Assert.True(aEnd.GetDateTimeOffset() <= finalVirtualNow);
                    }
                }
            }
        }
    }

    private static async Task<(int LotId, int ResourceId, int OrderId, DateTimeOffset Start, DateTimeOffset End)> GetFirstPlacementAsync(
        HttpClient client,
        string from,
        string to,
        CancellationToken ct)
    {
        JsonElement timeline = await client.GetFromJsonAsync<JsonElement>($"/api/v1/versions/live/timeline?from={from}&to={to}", ct);
        (int LotId, int ResourceId, int OrderId, DateTimeOffset Start, DateTimeOffset End)? earliest = null;
        foreach (JsonElement group in timeline.GetProperty("resourceTypes").EnumerateArray())
        {
            foreach (JsonElement resource in group.GetProperty("resources").EnumerateArray())
            {
                int resId = resource.GetProperty("id").GetInt32();
                foreach (JsonElement p in resource.GetProperty("placements").EnumerateArray())
                {
                    DateTimeOffset start = p.GetProperty("plannedStart").GetDateTimeOffset();
                    if (earliest is null || start < earliest.Value.Start)
                    {
                        earliest = (
                            p.GetProperty("lotId").GetInt32(),
                            resId,
                            p.GetProperty("orderId").GetInt32(),
                            start,
                            p.GetProperty("plannedEnd").GetDateTimeOffset());
                    }
                }
            }
        }

        Assert.NotNull(earliest);
        return earliest.Value;
    }

    private static JsonElement FindLotInOrder(JsonElement orderDetail, int lotId)
    {
        foreach (JsonElement op in orderDetail.GetProperty("operations").EnumerateArray())
        {
            foreach (JsonElement lot in op.GetProperty("lots").EnumerateArray())
            {
                if (lot.GetProperty("id").GetInt32() == lotId)
                {
                    return lot;
                }
            }
        }

        throw new InvalidOperationException($"Lot {lotId} not found in order detail.");
    }

    private static async Task<JsonElement> StartDemoSessionAsync(HttpClient client, CancellationToken ct)
    {
        HttpResponseMessage res = await SendWithCsrfAsync(client, HttpMethod.Post, "/api/v1/demo/session", null, ct);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    private static async Task<JsonElement> UpdateClockAsync(HttpClient client, object body, CancellationToken ct)
    {
        HttpResponseMessage res = await SendWithCsrfAsync(client, HttpMethod.Put, "/api/v1/demo/clock", body, ct);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadFromJsonAsync<JsonElement>(ct);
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
