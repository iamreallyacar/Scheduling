using System.Globalization;
using System.Net;
using System.Text.Json;
using TireScheduler.Api.Security;
using TireScheduler.Api.Tests.Fakes;
using TireScheduler.Api.Tests.TestData;
using static TireScheduler.Api.Tests.TestData.MasterDataTestData;
using static TireScheduler.Api.Tests.TestData.OrderTestData;
using static TireScheduler.Api.Tests.TestData.PlantTime;
using static TireScheduler.Api.Tests.TestData.SchedulingTestData;

namespace TireScheduler.Api.Tests.Scheduling;

public sealed class PlacementPreviewTests : IAsyncDisposable
{
    private readonly FakeLotActivity lotActivity = new();
    private readonly SchedulerApiFixture api;

    public PlacementPreviewTests(PostgresFixture postgres) =>
        api = SchedulerApiFixture.ForEachTest(postgres, replaceServices: lotActivity.ReplaceProgressIn);

    public ValueTask DisposeAsync() => api.DisposeAsync();

    [Fact]
    public async Task Preview_returns_calendar_aware_planned_end_without_writing_a_placement()
    {
        TestPlant plant = await CreatePlantAsync("PRV1");
        using ApiSession planner = await api.Factory.SignInAsRoleAsync(UserRole.Planner);
        JsonElement order = await CreateOrderAsync(planner, NewOrder("SO-PRV1", plant.ProductId, quantity: LotQuantity));
        int curingLotId = LotIds(order)[1];

        // Friday 22:00 pauses over the weekend and ends Monday 02:00.
        HttpResponseMessage response = await planner.PostAsync(
            $"{PlacementPath(LiveVersion, curingLotId)}/preview",
            Placement(plant.Press1, Berlin(20, 22)));
        JsonElement body = await ApiSession.ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(body.GetProperty("isValid").GetBoolean());
        Assert.Equal(curingLotId, body.GetProperty("lotId").GetInt32());
        Assert.Equal(plant.Press1, body.GetProperty("resourceId").GetInt32());
        Assert.Equal(Berlin(20, 22), body.GetProperty("plannedStart").GetDateTimeOffset());
        Assert.Equal(Berlin(23, 2), body.GetProperty("plannedEnd").GetDateTimeOffset());
        Assert.Empty(body.GetProperty("violations").EnumerateArray());

        // Read-only: the lot is still unscheduled.
        Assert.Contains(curingLotId, QueuedLotIds(await planner.GetJsonAsync(UnscheduledLotsPath(LiveVersion))));
    }

    [Fact]
    public async Task Preview_reports_rule_violations_including_R1_R4_and_R6_with_earliest_allowed_start()
    {
        TestPlant plant = await CreatePlantAsync("PRV2");
        using ApiSession planner = await api.Factory.SignInAsRoleAsync(UserRole.Planner);
        JsonElement order = await CreateOrderAsync(planner, NewOrder("SO-PRV2", plant.ProductId, quantity: LotQuantity));
        int[] lots = LotIds(order);
        int buildingLotId = lots[0];
        int curingLotId = lots[1];

        // Place stage 1 on Monday 08:00; preview stage 2 on wrong resource type (Builder1) and too early (Monday 09:00) -> R1 + R4.
        await PlaceLotAsync(planner, buildingLotId, plant.Builder1, Berlin(16, 8));

        HttpResponseMessage r1r4Response = await planner.PostAsync(
            $"{PlacementPath(LiveVersion, curingLotId)}/preview",
            Placement(plant.Builder1, Berlin(16, 9)));
        JsonElement r1r4Body = await ApiSession.ReadJsonAsync(r1r4Response);

        Assert.Equal(HttpStatusCode.OK, r1r4Response.StatusCode);
        Assert.False(r1r4Body.GetProperty("isValid").GetBoolean());
        Assert.Equal(Berlin(16, 9).AddMinutes(CuringLotMinutes), r1r4Body.GetProperty("plannedEnd").GetDateTimeOffset());
        List<JsonElement> violations = [.. r1r4Body.GetProperty("violations").EnumerateArray()];
        Assert.Contains(violations, v => v.GetProperty("rule").GetString() == "R1");
        JsonElement r4 = Assert.Single(violations, v => v.GetProperty("rule").GetString() == "R4");
        Assert.Equal(Berlin(16, 10), r4.GetProperty("earliestAllowedStart").GetDateTimeOffset());

        // Preview stage 2 on Sunday 10:00 (outside working time) -> R6 with null plannedEnd.
        HttpResponseMessage r6Response = await planner.PostAsync(
            $"{PlacementPath(LiveVersion, curingLotId)}/preview",
            Placement(plant.Press1, Berlin(22, 10)));
        JsonElement r6Body = await ApiSession.ReadJsonAsync(r6Response);

        Assert.Equal(HttpStatusCode.OK, r6Response.StatusCode);
        Assert.False(r6Body.GetProperty("isValid").GetBoolean());
        Assert.Equal(JsonValueKind.Null, r6Body.GetProperty("plannedEnd").ValueKind);
        Assert.Contains(r6Body.GetProperty("violations").EnumerateArray(), v => v.GetProperty("rule").GetString() == "R6");
    }

    [Fact]
    public async Task Preview_is_scoped_to_the_requested_schedule_version_and_readable_by_viewer()
    {
        TestPlant plant = await CreatePlantAsync("PRV3");
        using ApiSession planner = await api.Factory.SignInAsRoleAsync(UserRole.Planner);
        using ApiSession viewer = await api.Factory.SignInAsRoleAsync(UserRole.Viewer);
        JsonElement orderA = await CreateOrderAsync(planner, NewOrder("SO-PRV3-A", plant.ProductId, quantity: LotQuantity));
        JsonElement orderB = await CreateOrderAsync(planner, NewOrder("SO-PRV3-B", plant.ProductId, quantity: LotQuantity));

        // Create a scenario before placing orderA in live.
        HttpResponseMessage created = await planner.PostAsync("/api/v1/versions", new { name = "Preview Scenario", sourceVersionId = LiveVersion });
        int scenarioId = (await ApiSession.ReadJsonAsync(created)).GetProperty("id").GetInt32();

        // Place orderA's curing lot in live at Mon 08:00.
        await PlaceLotAsync(planner, LotIds(orderA)[1], plant.Press1, Berlin(16, 8));

        // Previewing orderB's curing lot at Mon 08:00 in live -> R2 overlap.
        JsonElement livePreview = await ApiSession.ReadJsonAsync(
            await viewer.PostAsync($"{PlacementPath(LiveVersion, LotIds(orderB)[1])}/preview", Placement(plant.Press1, Berlin(16, 8))));
        Assert.False(livePreview.GetProperty("isValid").GetBoolean());
        Assert.Contains(livePreview.GetProperty("violations").EnumerateArray(), v => v.GetProperty("rule").GetString() == "R2");

        // Previewing the same slot in the scenario (where orderA is not placed) -> valid!
        JsonElement scenarioPreview = await ApiSession.ReadJsonAsync(
            await viewer.PostAsync($"{PlacementPath(scenarioId.ToString(CultureInfo.InvariantCulture), LotIds(orderB)[1])}/preview", Placement(plant.Press1, Berlin(16, 8))));
        Assert.True(scenarioPreview.GetProperty("isValid").GetBoolean());
        Assert.Empty(scenarioPreview.GetProperty("violations").EnumerateArray());
    }

    private Task<TestPlant> CreatePlantAsync(string prefix) => SchedulingTestData.CreatePlantAsync(api.Factory, prefix);
}
