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

public sealed class ScheduleVersionTests(PostgresFixture postgres) : IAsyncDisposable
{
    private readonly SchedulerApiFixture api = SchedulerApiFixture.ForEachTest(postgres);

    public ValueTask DisposeAsync() => api.DisposeAsync();

    [Fact]
    public async Task Planners_manage_scenarios_while_live_is_protected_and_viewers_are_read_only()
    {
        using ApiSession planner = await api.Factory.SignInAsRoleAsync(UserRole.Planner);
        using ApiSession viewer = await api.Factory.SignInAsRoleAsync(UserRole.Viewer);

        // Initial list has only Live, protected from rename and delete.
        JsonElement initialList = await ApiSession.ReadJsonAsync(await viewer.GetAsync("/api/v1/versions"));
        Assert.Single(initialList.EnumerateArray());
        JsonElement live = initialList[0];
        Assert.Equal("Live", live.GetProperty("name").GetString());
        Assert.True(live.GetProperty("isLive").GetBoolean());
        Assert.False(live.GetProperty("actions").GetProperty("canRename").GetBoolean());
        Assert.False(live.GetProperty("actions").GetProperty("canDelete").GetBoolean());

        // Viewer cannot create, rename, or delete.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsync("/api/v1/versions", new { name = "Viewer Try" })).StatusCode);

        // Live cannot be renamed or deleted (by alias or numeric id).
        string liveId = live.GetProperty("id").GetInt32().ToString(CultureInfo.InvariantCulture);
        HttpResponseMessage renameLive = await planner.PutAsync("/api/v1/versions/live", new { name = "Renamed" });
        await ProblemAssert.HasProblemAsync(renameLive, HttpStatusCode.Conflict, ProblemCodes.LiveVersionProtected);

        HttpResponseMessage deleteLive = await planner.DeleteAsync($"/api/v1/versions/{liveId}");
        await ProblemAssert.HasProblemAsync(deleteLive, HttpStatusCode.Conflict, ProblemCodes.LiveVersionProtected);

        // Create scenario with trimmed name.
        HttpResponseMessage createdResponse = await planner.PostAsync("/api/v1/versions", new { name = "  Overtime Plan  " });
        Assert.Equal(HttpStatusCode.Created, createdResponse.StatusCode);
        JsonElement created = await ApiSession.ReadJsonAsync(createdResponse);
        int scenarioId = created.GetProperty("id").GetInt32();
        string scenarioPath = scenarioId.ToString(CultureInfo.InvariantCulture);
        Assert.Equal("Overtime Plan", created.GetProperty("name").GetString());
        Assert.False(created.GetProperty("isLive").GetBoolean());
        Assert.True(created.GetProperty("actions").GetProperty("canRename").GetBoolean());
        Assert.True(created.GetProperty("actions").GetProperty("canDelete").GetBoolean());

        // Case-insensitive duplicate name rejected (both against scenario and against Live).
        HttpResponseMessage dupScenario = await planner.PostAsync("/api/v1/versions", new { name = "overtime plan" });
        await ProblemAssert.HasProblemAsync(dupScenario, HttpStatusCode.Conflict, ProblemCodes.ConflictDuplicate);

        HttpResponseMessage dupLive = await planner.PostAsync("/api/v1/versions", new { name = "LIVE" });
        Assert.Equal(HttpStatusCode.Conflict, dupLive.StatusCode);

        // Rename scenario.
        HttpResponseMessage renamedResponse = await planner.PutAsync($"/api/v1/versions/{scenarioPath}", new { name = "  Weekend Shift  " });
        Assert.Equal(HttpStatusCode.OK, renamedResponse.StatusCode);
        Assert.Equal("Weekend Shift", (await ApiSession.ReadJsonAsync(renamedResponse)).GetProperty("name").GetString());

        // Viewer cannot rename or delete existing scenario.
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsync($"/api/v1/versions/{scenarioPath}", new { name = "Nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.DeleteAsync($"/api/v1/versions/{scenarioPath}")).StatusCode);

        // Delete scenario.
        Assert.Equal(HttpStatusCode.NoContent, (await planner.DeleteAsync($"/api/v1/versions/{scenarioPath}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await planner.GetAsync($"/api/v1/versions/{scenarioPath}/timeline?from=2026-11-16&to=2026-11-16")).StatusCode);
    }

    [Fact]
    public async Task Scenario_clones_placements_and_isolates_edits_from_live()
    {
        TestPlant plant = await CreatePlantAsync(api.Factory, "SCEN1");
        using ApiSession planner = await api.Factory.SignInAsRoleAsync(UserRole.Planner);
        JsonElement order = await CreateOrderAsync(planner, NewOrder("SO-SCEN-1", plant.ProductId, quantity: LotQuantity));
        int[] lots = LotIds(order);
        int buildingLotId = lots[0];
        int curingLotId = lots[1];

        // Place building lot in live.
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync(PlacementPath(LiveVersion, buildingLotId), Placement(plant.Builder1, Berlin(16, 8)))).StatusCode);

        // Create scenario cloned from live.
        JsonElement scenarioA = await ApiSession.ReadJsonAsync(await planner.PostAsync("/api/v1/versions", new { name = "Scenario A", sourceVersionId = LiveVersion }));
        string scenarioAPath = scenarioA.GetProperty("id").GetInt32().ToString(CultureInfo.InvariantCulture);

        // Scenario A has buildingLotId placed and curingLotId unscheduled.
        JsonElement unscheduledA = await ApiSession.ReadJsonAsync(await planner.GetAsync(UnscheduledLotsPath(scenarioAPath)));
        Assert.Equal([curingLotId], unscheduledA.EnumerateArray().Select(l => l.GetProperty("id").GetInt32()).ToArray());

        // Place curingLotId in Scenario A only; live remains untouched.
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync(PlacementPath(scenarioAPath, curingLotId), Placement(plant.Press1, Berlin(16, 14)))).StatusCode);
        Assert.Empty((await ApiSession.ReadJsonAsync(await planner.GetAsync(UnscheduledLotsPath(scenarioAPath)))).EnumerateArray());
        JsonElement unscheduledLive = await ApiSession.ReadJsonAsync(await planner.GetAsync(UnscheduledLotsPath(LiveVersion)));
        Assert.Equal([curingLotId], unscheduledLive.EnumerateArray().Select(l => l.GetProperty("id").GetInt32()).ToArray());

        // Timeline for Scenario A shows curingLotId with canRecordProgress = false because it is not placed in live.
        JsonElement timelineA = await ApiSession.ReadJsonAsync(await planner.GetAsync($"/api/v1/versions/{scenarioAPath}/timeline?from=2026-11-16&to=2026-11-16"));
        JsonElement curingBar = timelineA.GetProperty("resourceTypes").EnumerateArray()
            .SelectMany(rt => rt.GetProperty("resources").EnumerateArray())
            .SelectMany(r => r.GetProperty("placements").EnumerateArray())
            .Single(p => p.GetProperty("lotId").GetInt32() == curingLotId);
        Assert.False(curingBar.GetProperty("actions").GetProperty("canRecordProgress").GetBoolean());

        // Clone Scenario B from Scenario A: it inherits both placements.
        JsonElement scenarioB = await ApiSession.ReadJsonAsync(await planner.PostAsync("/api/v1/versions", new { name = "Scenario B", sourceVersionId = scenarioAPath }));
        string scenarioBPath = scenarioB.GetProperty("id").GetInt32().ToString(CultureInfo.InvariantCulture);
        Assert.Empty((await ApiSession.ReadJsonAsync(await planner.GetAsync(UnscheduledLotsPath(scenarioBPath)))).EnumerateArray());
    }

    [Fact]
    public async Task Started_lots_are_immutable_in_scenarios_and_order_cancellation_removes_unstarted_across_all_versions()
    {
        TestPlant plant = await CreatePlantAsync(api.Factory, "SCEN2");
        using ApiSession planner = await api.Factory.SignInAsRoleAsync(UserRole.Planner);
        JsonElement order1 = await CreateOrderAsync(planner, NewOrder("SO-SCEN-2A", plant.ProductId, quantity: LotQuantity));
        JsonElement order2 = await CreateOrderAsync(planner, NewOrder("SO-SCEN-2B", plant.ProductId, quantity: LotQuantity));
        int order2Id = order2.GetProperty("id").GetInt32();
        int startedLotId = LotIds(order1)[0];
        int cancelLotId = LotIds(order2)[0];

        // Place startedLotId in live and record actualStart.
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync(PlacementPath(LiveVersion, startedLotId), Placement(plant.Builder1, Berlin(16, 8)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync($"/api/v1/lots/{startedLotId}/progress", new { actualStart = Berlin(16, 8) })).StatusCode);

        // Create scenario cloned from live and also place cancelLotId in the scenario.
        JsonElement scenario = await ApiSession.ReadJsonAsync(await planner.PostAsync("/api/v1/versions", new { name = "Cancel Test", sourceVersionId = LiveVersion }));
        string scenarioPath = scenario.GetProperty("id").GetInt32().ToString(CultureInfo.InvariantCulture);
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsync(PlacementPath(scenarioPath, cancelLotId), Placement(plant.Builder1, Berlin(17, 8)))).StatusCode);

        // R8: startedLotId cannot be moved or removed in the scenario.
        HttpResponseMessage moveStarted = await planner.PutAsync(PlacementPath(scenarioPath, startedLotId), Placement(plant.Builder1, Berlin(18, 8)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, moveStarted.StatusCode);
        HttpResponseMessage removeStarted = await planner.DeleteAsync(PlacementPath(scenarioPath, startedLotId));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, removeStarted.StatusCode);

        // Cancel order2: its unstarted placement in the scenario is removed atomically.
        Assert.Equal(HttpStatusCode.NoContent, (await planner.PostAsync($"/api/v1/orders/{order2Id}/cancel")).StatusCode);
        JsonElement timeline = await ApiSession.ReadJsonAsync(await planner.GetAsync($"/api/v1/versions/{scenarioPath}/timeline?from=2026-11-17&to=2026-11-17"));
        int[] placedLotIds = timeline.GetProperty("resourceTypes").EnumerateArray()
            .SelectMany(rt => rt.GetProperty("resources").EnumerateArray())
            .SelectMany(r => r.GetProperty("placements").EnumerateArray())
            .Select(p => p.GetProperty("lotId").GetInt32())
            .ToArray();
        Assert.DoesNotContain(cancelLotId, placedLotIds);
    }
}
