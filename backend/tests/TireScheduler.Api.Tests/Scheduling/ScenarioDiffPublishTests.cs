using System.Globalization;
using System.Net;
using System.Text.Json;
using TireScheduler.Api.Errors;
using TireScheduler.Api.Security;
using TireScheduler.Api.Tests.TestData;
using static TireScheduler.Api.Tests.TestData.OrderTestData;
using static TireScheduler.Api.Tests.TestData.PlantTime;
using static TireScheduler.Api.Tests.TestData.SchedulingTestData;

namespace TireScheduler.Api.Tests.Scheduling;

public sealed class ScenarioDiffPublishTests(PostgresFixture postgres) : IAsyncDisposable
{
    private readonly SchedulerApiFixture api = SchedulerApiFixture.ForEachTest(postgres);

    public ValueTask DisposeAsync() => api.DisposeAsync();

    [Fact]
    public async Task Diff_reports_kpi_and_placement_deltas_and_viewers_cannot_publish()
    {
        TestPlant plant = await CreatePlantAsync(api.Factory, "DIFF1");
        using ApiSession planner = await api.Factory.SignInAsRoleAsync(UserRole.Planner);
        using ApiSession viewer = await api.Factory.SignInAsRoleAsync(UserRole.Viewer);

        JsonElement order1 = await CreateOrderAsync(planner, NewOrder("SO-DIFF-1", plant.ProductId, quantity: LotQuantity));
        JsonElement order2 = await CreateOrderAsync(planner, NewOrder("SO-DIFF-2", plant.ProductId, quantity: LotQuantity));
        int[] lots1 = LotIds(order1);
        int[] lots2 = LotIds(order2);

        // Live: order1 building placed on Builder1 Mon 08:00, order2 building placed on Builder1 Tue 08:00.
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync(PlacementPath(LiveVersion, lots1[0]), Placement(plant.Builder1, Berlin(16, 8)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync(PlacementPath(LiveVersion, lots2[0]), Placement(plant.Builder1, Berlin(17, 8)))).StatusCode);

        // Live cannot be diffed or published to itself.
        await ProblemAssert.HasProblemAsync(await viewer.GetAsync("/api/v1/versions/live/diff"), HttpStatusCode.Conflict, ProblemCodes.LiveVersionProtected);
        await ProblemAssert.HasProblemAsync(
            await planner.PostAsync("/api/v1/versions/live/publish", new { liveFingerprint = "abc" }),
            HttpStatusCode.Conflict,
            ProblemCodes.LiveVersionProtected);

        // Create scenario from live.
        JsonElement scenario = await ApiSession.ReadJsonAsync(await planner.PostAsync("/api/v1/versions", new { name = "Replan", sourceVersionId = LiveVersion }));
        string scenarioPath = scenario.GetProperty("id").GetInt32().ToString(CultureInfo.InvariantCulture);

        // In scenario:
        // - Move lots1[0] to Builder1 at 10:00
        // - Add lots1[1] on Press1 at 16:00
        // - Remove lots2[0]
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync(PlacementPath(scenarioPath, lots1[0]), Placement(plant.Builder1, Berlin(16, 10)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync(PlacementPath(scenarioPath, lots1[1]), Placement(plant.Press1, Berlin(16, 16)))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await planner.DeleteAsync(PlacementPath(scenarioPath, lots2[0]))).StatusCode);

        // Viewer can inspect diff.
        HttpResponseMessage diffResponse = await viewer.GetAsync($"/api/v1/versions/{scenarioPath}/diff");
        Assert.Equal(HttpStatusCode.OK, diffResponse.StatusCode);
        JsonElement diff = await ApiSession.ReadJsonAsync(diffResponse);

        Assert.Equal("Replan", diff.GetProperty("versionName").GetString());
        Assert.True(diff.GetProperty("canPublish").GetBoolean());
        Assert.Empty(diff.GetProperty("blockers").EnumerateArray());
        string fingerprint = diff.GetProperty("liveFingerprint").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(fingerprint));

        JsonElement kpis = diff.GetProperty("kpis");
        Assert.Equal(2, kpis.GetProperty("liveScheduledLots").GetInt32());
        Assert.Equal(2, kpis.GetProperty("scenarioScheduledLots").GetInt32());
        Assert.Equal(0, kpis.GetProperty("scheduledLotsDelta").GetInt32());
        Assert.Equal(2, kpis.GetProperty("liveUnscheduledLots").GetInt32());
        Assert.Equal(2, kpis.GetProperty("scenarioUnscheduledLots").GetInt32());

        JsonElement[] deltas = [.. diff.GetProperty("deltas").EnumerateArray()];
        Assert.Equal(3, deltas.Length);
        Assert.Contains(deltas, d => d.GetProperty("lotId").GetInt32() == lots1[0] && d.GetProperty("kind").GetString() == "Moved");
        Assert.Contains(deltas, d => d.GetProperty("lotId").GetInt32() == lots1[1] && d.GetProperty("kind").GetString() == "Added");
        Assert.Contains(deltas, d => d.GetProperty("lotId").GetInt32() == lots2[0] && d.GetProperty("kind").GetString() == "Removed");

        // Viewer cannot publish.
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await viewer.PostAsync($"/api/v1/versions/{scenarioPath}/publish", new { liveFingerprint = fingerprint })).StatusCode);
    }

    [Fact]
    public async Task Publish_rejects_stale_fingerprint_and_blockers_and_applies_atomically()
    {
        TestPlant plant = await CreatePlantAsync(api.Factory, "PUB1");
        using ApiSession admin = await api.Factory.SignInAsRoleAsync(UserRole.Admin);
        using ApiSession planner = await api.Factory.SignInAsRoleAsync(UserRole.Planner);

        JsonElement order1 = await CreateOrderAsync(planner, NewOrder("SO-PUB-1", plant.ProductId, quantity: LotQuantity));
        JsonElement order2 = await CreateOrderAsync(planner, NewOrder("SO-PUB-2", plant.ProductId, quantity: LotQuantity));
        int[] lots1 = LotIds(order1);
        int[] lots2 = LotIds(order2);

        // Live: place lots1[0] and lots2[0].
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync(PlacementPath(LiveVersion, lots1[0]), Placement(plant.Builder1, Berlin(16, 8)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync(PlacementPath(LiveVersion, lots2[0]), Placement(plant.Builder1, Berlin(17, 8)))).StatusCode);

        // Create scenario from live.
        JsonElement scenario = await ApiSession.ReadJsonAsync(await planner.PostAsync("/api/v1/versions", new { name = "Clean Publish", sourceVersionId = LiveVersion }));
        string scenarioPath = scenario.GetProperty("id").GetInt32().ToString(CultureInfo.InvariantCulture);

        // Move lots2[0] in scenario and add lots1[1].
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync(PlacementPath(scenarioPath, lots2[0]), Placement(plant.Builder1, Berlin(17, 10)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync(PlacementPath(scenarioPath, lots1[1]), Placement(plant.Press1, Berlin(16, 14)))).StatusCode);

        // Capture initial diff fingerprint.
        JsonElement initialDiff = await ApiSession.ReadJsonAsync(await planner.GetAsync($"/api/v1/versions/{scenarioPath}/diff"));
        string staleFingerprint = initialDiff.GetProperty("liveFingerprint").GetString()!;

        // Now start lots1[0] in live (changes live fingerprint, while keeping same slot as scenario).
        DateTimeOffset startedAt = DateTimeOffset.UtcNow.AddMinutes(-30);
        startedAt = new DateTimeOffset(startedAt.Year, startedAt.Month, startedAt.Day, startedAt.Hour, startedAt.Minute, 0, TimeSpan.Zero);
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync($"/api/v1/lots/{lots1[0]}/progress", new { actualStart = startedAt })).StatusCode);

        // Publishing with stale fingerprint fails with 409 PublishStale.
        await ProblemAssert.HasProblemAsync(
            await planner.PostAsync($"/api/v1/versions/{scenarioPath}/publish", new { liveFingerprint = staleFingerprint }),
            HttpStatusCode.Conflict,
            ProblemCodes.PublishStale);

        // Deactivate Press1 to introduce an R1 conflict in the scenario.
        Assert.Equal(
            HttpStatusCode.OK,
            (await admin.PutAsync($"/api/v1/resources/{plant.Press1}", new { name = $"Press 1 PUB1", resourceTypeId = plant.CuringTypeId, isActive = false })).StatusCode);

        JsonElement blockedDiff = await ApiSession.ReadJsonAsync(await planner.GetAsync($"/api/v1/versions/{scenarioPath}/diff"));
        Assert.False(blockedDiff.GetProperty("canPublish").GetBoolean());
        Assert.Contains(blockedDiff.GetProperty("blockers").EnumerateArray(), b => b.GetProperty("kind").GetString() == "Conflict");
        string freshFingerprint = blockedDiff.GetProperty("liveFingerprint").GetString()!;

        await ProblemAssert.HasProblemAsync(
            await planner.PostAsync($"/api/v1/versions/{scenarioPath}/publish", new { liveFingerprint = freshFingerprint }),
            HttpStatusCode.UnprocessableEntity,
            ProblemCodes.PublishBlocked);

        // Reactivate Press1; now diff is clean and publishable.
        Assert.Equal(
            HttpStatusCode.OK,
            (await admin.PutAsync($"/api/v1/resources/{plant.Press1}", new { name = $"Press 1 PUB1", resourceTypeId = plant.CuringTypeId, isActive = true })).StatusCode);

        JsonElement cleanDiff = await ApiSession.ReadJsonAsync(await planner.GetAsync($"/api/v1/versions/{scenarioPath}/diff"));
        Assert.True(cleanDiff.GetProperty("canPublish").GetBoolean());
        string publishFingerprint = cleanDiff.GetProperty("liveFingerprint").GetString()!;

        HttpResponseMessage publishResponse = await planner.PostAsync(
            $"/api/v1/versions/{scenarioPath}/publish",
            new { liveFingerprint = publishFingerprint, deleteScenarioAfterPublish = true });
        Assert.Equal(HttpStatusCode.OK, publishResponse.StatusCode);
        JsonElement published = await ApiSession.ReadJsonAsync(publishResponse);
        Assert.True(published.GetProperty("scenarioDeleted").GetBoolean());
        Assert.Equal(1, published.GetProperty("addedCount").GetInt32());
        Assert.Equal(0, published.GetProperty("removedCount").GetInt32());
        Assert.Equal(1, published.GetProperty("movedCount").GetInt32());

        // Scenario is deleted and live now has lots1[1] placed and lots1[0] preserved.
        Assert.Equal(HttpStatusCode.NotFound, (await planner.GetAsync($"/api/v1/versions/{scenarioPath}/diff")).StatusCode);
        JsonElement unscheduledLive = await ApiSession.ReadJsonAsync(await planner.GetAsync(UnscheduledLotsPath(LiveVersion)));
        Assert.Equal([lots2[1]], unscheduledLive.EnumerateArray().Select(l => l.GetProperty("id").GetInt32()).ToArray());
    }

    [Fact]
    public async Task Diff_and_publish_block_started_live_lot_mismatch()
    {
        TestPlant plant = await CreatePlantAsync(api.Factory, "MISM1");
        using ApiSession planner = await api.Factory.SignInAsRoleAsync(UserRole.Planner);

        JsonElement order = await CreateOrderAsync(planner, NewOrder("SO-MISM-1", plant.ProductId, quantity: LotQuantity));
        int[] lots = LotIds(order);

        // Create empty scenario before placing lots[0] in live.
        JsonElement scenario = await ApiSession.ReadJsonAsync(await planner.PostAsync("/api/v1/versions", new { name = "Before Start", sourceVersionId = LiveVersion }));
        string scenarioPath = scenario.GetProperty("id").GetInt32().ToString(CultureInfo.InvariantCulture);

        // Place and start lots[0] in live.
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync(PlacementPath(LiveVersion, lots[0]), Placement(plant.Builder1, Berlin(16, 8)))).StatusCode);
        DateTimeOffset startedAt = DateTimeOffset.UtcNow.AddMinutes(-20);
        startedAt = new DateTimeOffset(startedAt.Year, startedAt.Month, startedAt.Day, startedAt.Hour, startedAt.Minute, 0, TimeSpan.Zero);
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync($"/api/v1/lots/{lots[0]}/progress", new { actualStart = startedAt })).StatusCode);

        JsonElement diff = await ApiSession.ReadJsonAsync(await planner.GetAsync($"/api/v1/versions/{scenarioPath}/diff"));
        Assert.False(diff.GetProperty("canPublish").GetBoolean());
        Assert.Contains(diff.GetProperty("blockers").EnumerateArray(), b => b.GetProperty("kind").GetString() == "StartedLotMismatch");

        await ProblemAssert.HasProblemAsync(
            await planner.PostAsync($"/api/v1/versions/{scenarioPath}/publish", new { liveFingerprint = diff.GetProperty("liveFingerprint").GetString()! }),
            HttpStatusCode.UnprocessableEntity,
            ProblemCodes.PublishBlocked);
    }

    [Fact]
    public async Task Concurrent_publish_placement_progress_and_cancel_serialize_without_partial_or_conflicted_live_state()
    {
        TestPlant plant = await CreatePlantAsync(api.Factory, "CHAOS1");
        using ApiSession admin = await api.Factory.SignInAsRoleAsync(UserRole.Admin);
        using ApiSession planner1 = await api.Factory.SignInAsRoleAsync(UserRole.Planner);
        using ApiSession planner2 = await api.Factory.SignInAsRoleAsync(UserRole.Planner);
        using ApiSession planner3 = await api.Factory.SignInAsRoleAsync(UserRole.Planner);
        using ApiSession planner4 = await api.Factory.SignInAsRoleAsync(UserRole.Planner);

        Random rng = new(42019);
        int[] orderIds = new int[4];
        int[][] orderLots = new int[4][];
        for (int i = 0; i < 4; i++)
        {
            JsonElement order = await CreateOrderAsync(planner1, NewOrder($"SO-CHAOS-{i + 1}", plant.ProductId, quantity: LotQuantity));
            orderIds[i] = order.GetProperty("id").GetInt32();
            orderLots[i] = LotIds(order);
        }

        // Seed initial live placement for order 0.
        Assert.Equal(HttpStatusCode.OK, (await planner1.PutAsync(PlacementPath(LiveVersion, orderLots[0][0]), Placement(plant.Builder1, Berlin(16, 8)))).StatusCode);

        // Create two competing scenarios from live.
        JsonElement scenA = await ApiSession.ReadJsonAsync(await planner1.PostAsync("/api/v1/versions", new { name = "Chaos A", sourceVersionId = LiveVersion }));
        JsonElement scenB = await ApiSession.ReadJsonAsync(await planner1.PostAsync("/api/v1/versions", new { name = "Chaos B", sourceVersionId = LiveVersion }));
        string scenAPath = scenA.GetProperty("id").GetInt32().ToString(CultureInfo.InvariantCulture);
        string scenBPath = scenB.GetProperty("id").GetInt32().ToString(CultureInfo.InvariantCulture);

        // Scenario A places order 1 on Builder1 Mon 14:00, order 2 on Builder1 Tue 08:00.
        Assert.Equal(HttpStatusCode.OK, (await planner1.PutAsync(PlacementPath(scenAPath, orderLots[1][0]), Placement(plant.Builder1, Berlin(16, 14)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await planner1.PutAsync(PlacementPath(scenAPath, orderLots[2][0]), Placement(plant.Builder1, Berlin(17, 8)))).StatusCode);

        // Scenario B places order 1 on Builder1 Tue 14:00, order 3 on Builder1 Mon 14:00.
        Assert.Equal(HttpStatusCode.OK, (await planner1.PutAsync(PlacementPath(scenBPath, orderLots[1][0]), Placement(plant.Builder1, Berlin(17, 14)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await planner1.PutAsync(PlacementPath(scenBPath, orderLots[3][0]), Placement(plant.Builder1, Berlin(16, 14)))).StatusCode);

        string fpA = (await ApiSession.ReadJsonAsync(await planner1.GetAsync($"/api/v1/versions/{scenAPath}/diff"))).GetProperty("liveFingerprint").GetString()!;
        string fpB = (await ApiSession.ReadJsonAsync(await planner2.GetAsync($"/api/v1/versions/{scenBPath}/diff"))).GetProperty("liveFingerprint").GetString()!;

        // Fire concurrent publish A, publish B, live placement, lot progress, calendar holiday edit, and order cancel.
        List<(string Name, Func<Task<HttpResponseMessage>> Run)> ops =
        [
            ("publishA", () => planner1.PostAsync($"/api/v1/versions/{scenAPath}/publish", new { liveFingerprint = fpA })),
            ("publishB", () => planner2.PostAsync($"/api/v1/versions/{scenBPath}/publish", new { liveFingerprint = fpB })),
            ("placeLive", () => planner3.PutAsync(PlacementPath(LiveVersion, orderLots[2][0]), Placement(plant.Builder1, Berlin(18, 8)))),
            ("progress", () => planner4.PutAsync($"/api/v1/lots/{orderLots[0][0]}/progress", new { actualStart = new DateTimeOffset(2025, 1, 10, 8, 0, 0, TimeSpan.Zero) })),
            ("holiday", () => admin.PostAsync("/api/v1/holidays", new { date = "2026-12-25", name = "Chaos Holiday" })),
            ("cancel", () => planner3.PostAsync($"/api/v1/orders/{orderIds[3]}/cancel", new { })),
        ];
        // Deterministic Fisher-Yates shuffle.
        for (int i = ops.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (ops[i], ops[j]) = (ops[j], ops[i]);
        }

        HttpResponseMessage[] results = await Task.WhenAll(ops.Select(op => op.Run()));
        Dictionary<string, HttpStatusCode> statusByOp = [];
        for (int i = 0; i < ops.Count; i++)
        {
            statusByOp[ops[i].Name] = results[i].StatusCode;
            Assert.True(
                results[i].StatusCode is HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.NoContent or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity,
                $"Unexpected status for {ops[i].Name}: {results[i].StatusCode}: {await results[i].Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        }

        // At most one of the two competing publishes with the same initial fingerprint can succeed.
        int publishSuccessCount = (statusByOp["publishA"] == HttpStatusCode.OK ? 1 : 0) + (statusByOp["publishB"] == HttpStatusCode.OK ? 1 : 0);
        Assert.True(publishSuccessCount <= 1, $"Expected at most 1 publish to succeed, got {publishSuccessCount}.");

        // Verify observable atomic invariants on the live timeline.
        JsonElement timeline = await ApiSession.ReadJsonAsync(await planner1.GetAsync("/api/v1/versions/live/timeline?from=2026-11-16&to=2026-11-23"));
        HashSet<int> livePlacedLots = [];
        foreach (JsonElement type in timeline.GetProperty("resourceTypes").EnumerateArray())
        {
            foreach (JsonElement resource in type.GetProperty("resources").EnumerateArray())
            {
                foreach (JsonElement placement in resource.GetProperty("placements").EnumerateArray())
                {
                    livePlacedLots.Add(placement.GetProperty("lotId").GetInt32());
                }
            }
        }

        // Started lot (order 0) is always preserved in live (R8).
        Assert.Contains(orderLots[0][0], livePlacedLots);
        // Cancelled order (order 3) must never remain placed in live (R8).
        Assert.DoesNotContain(orderLots[3][0], livePlacedLots);
        // If publish A succeeded, both of its unstarted lots must be placed atomically.
        if (statusByOp["publishA"] == HttpStatusCode.OK)
        {
            Assert.Contains(orderLots[1][0], livePlacedLots);
            Assert.Contains(orderLots[2][0], livePlacedLots);
        }
        // If publish B succeeded, order 1 must be placed in live.
        if (statusByOp["publishB"] == HttpStatusCode.OK)
        {
            Assert.Contains(orderLots[1][0], livePlacedLots);
        }

        // Live schedule must have zero conflicts after concurrent operations settle.
        JsonElement conflicts = await ApiSession.ReadJsonAsync(await planner1.GetAsync("/api/v1/versions/live/conflicts"));
        Assert.Empty(conflicts.EnumerateArray());
    }

    [Fact]
    public async Task Order_with_extreme_due_date_is_rejected_with_400_instead_of_poisoning_reads()
    {
        TestPlant plant = await CreatePlantAsync(api.Factory, "EXTDATE1");
        using ApiSession planner = await api.Factory.SignInAsRoleAsync(UserRole.Planner);

        HttpResponseMessage response = await planner.PostAsync("/api/v1/orders", new
        {
            orderNo = "SO-EXTREME-1",
            customerName = "Extreme Date Customer",
            productId = plant.ProductId,
            quantity = LotQuantity,
            dueDate = "9999-12-31",
            priority = "Normal",
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
