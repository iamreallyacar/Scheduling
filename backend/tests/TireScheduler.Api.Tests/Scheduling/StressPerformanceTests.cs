using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using TireScheduler.Api.Security;
using TireScheduler.PlantGenerator;
using TireScheduler.PlantLoader;
using static TireScheduler.Api.Tests.TestData.OrderTestData;

namespace TireScheduler.Api.Tests.Scheduling;

// F-NFR-5 (AC-242): API schedule-view and interactive reads on the loaded stress preset (25 machines x 2 weeks).
public sealed class StressPerformanceTests(PostgresFixture postgres, ITestOutputHelper output)
{
    private const double ApiTargetMs = 500.0;

    private static readonly DateOnly StartMonday = new(2026, 11, 16);

    [Fact]
    public async Task AC_242_api_schedule_reads_stay_under_500ms_on_stress_preset()
    {
        await using SchedulerApiFactory factory = new(postgres.NewDatabaseConnectionString());
        LoaderSettings settings = new(
            "stress",
            PlantPresets.Stress,
            Seed: 1,
            StartMonday,
            new Uri("https://localhost"),
            SchedulerApiFactory.AdminEmail,
            SchedulerApiFactory.AdminPassword,
            PlaceSchedule: true);

        using HttpClient loaderClient = factory.NewCookieKeepingClient();
        await using StringWriter outWriter = new(CultureInfo.InvariantCulture);
        await using StringWriter errWriter = new(CultureInfo.InvariantCulture);
        int exitCode = await LoaderRun.RunAsync(
            settings,
            loaderClient,
            outWriter,
            errWriter,
            TestContext.Current.CancellationToken);
        Assert.True(exitCode == 0, errWriter.ToString());

        using ApiSession planner = await factory.SignInAsRoleAsync(UserRole.Planner);
        JsonElement products = await planner.GetJsonAsync("/api/v1/products");
        int firstProductId = products[0].GetProperty("id").GetInt32();
        JsonElement unplacedOrder = await CreateOrderAsync(
            planner,
            NewOrder("SO-STRESS-BENCH", firstProductId, quantity: 100, dueDate: "2026-12-10"));
        int unplacedOrderId = unplacedOrder.GetProperty("id").GetInt32();
        int unplacedLotId = LotIds(unplacedOrder)[0];

        string timelineUrl = $"/api/v1/versions/live/timeline?from={StartMonday:yyyy-MM-dd}&to={StartMonday.AddDays(13):yyyy-MM-dd}";
        string conflictsUrl = "/api/v1/versions/live/conflicts";
        string unscheduledUrl = "/api/v1/versions/live/unscheduled-lots";
        string dashboardUrl = "/api/v1/versions/live/dashboard";
        string earliestSlotUrl = $"/api/v1/versions/live/lots/{unplacedLotId}/earliest-slot";
        string asapProposalUrl = $"/api/v1/versions/live/orders/{unplacedOrderId}/asap-proposal";

        // Warm up EF query plans and caches before timing.
        Assert.Equal(HttpStatusCode.OK, (await planner.GetAsync(timelineUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await planner.GetAsync(conflictsUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await planner.GetAsync(unscheduledUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await planner.GetAsync(dashboardUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await planner.GetAsync(earliestSlotUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await planner.PostAsync(asapProposalUrl, null)).StatusCode);

        double timelineMs = await MeasureGetMsAsync(planner, timelineUrl);
        double conflictsMs = await MeasureGetMsAsync(planner, conflictsUrl);
        double unscheduledMs = await MeasureGetMsAsync(planner, unscheduledUrl);
        double dashboardMs = await MeasureGetMsAsync(planner, dashboardUrl);
        double earliestSlotMs = await MeasureGetMsAsync(planner, earliestSlotUrl);
        double asapProposalMs = await MeasurePostMsAsync(planner, asapProposalUrl);

        output.WriteLine("Stress API timings:");
        output.WriteLine($"  GET timeline (2w): {timelineMs:F2} ms");
        output.WriteLine($"  GET conflicts: {conflictsMs:F2} ms");
        output.WriteLine($"  GET unscheduled-lots: {unscheduledMs:F2} ms");
        output.WriteLine($"  GET dashboard: {dashboardMs:F2} ms");
        output.WriteLine($"  GET earliest-slot: {earliestSlotMs:F2} ms");
        output.WriteLine($"  POST asap-proposal: {asapProposalMs:F2} ms");

        Assert.True(timelineMs < ApiTargetMs, $"GET timeline took {timelineMs:F2} ms (target < {ApiTargetMs} ms).");
        Assert.True(conflictsMs < ApiTargetMs, $"GET conflicts took {conflictsMs:F2} ms (target < {ApiTargetMs} ms).");
        Assert.True(unscheduledMs < ApiTargetMs, $"GET unscheduled-lots took {unscheduledMs:F2} ms (target < {ApiTargetMs} ms).");
        Assert.True(dashboardMs < ApiTargetMs, $"GET dashboard took {dashboardMs:F2} ms (target < {ApiTargetMs} ms).");
        Assert.True(earliestSlotMs < ApiTargetMs, $"GET earliest-slot took {earliestSlotMs:F2} ms (target < {ApiTargetMs} ms).");
        Assert.True(asapProposalMs < ApiTargetMs, $"POST asap-proposal took {asapProposalMs:F2} ms (target < {ApiTargetMs} ms).");
    }

    private static async Task<double> MeasureGetMsAsync(ApiSession session, string url)
    {
        Stopwatch sw = Stopwatch.StartNew();
        HttpResponseMessage response = await session.GetAsync(url);
        sw.Stop();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return sw.Elapsed.TotalMilliseconds;
    }

    private static async Task<double> MeasurePostMsAsync(ApiSession session, string url)
    {
        Stopwatch sw = Stopwatch.StartNew();
        HttpResponseMessage response = await session.PostAsync(url, null);
        sw.Stop();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return sw.Elapsed.TotalMilliseconds;
    }
}
