using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using TireScheduler.Api.Security;
using TireScheduler.Api.Tests.TestData;
using static TireScheduler.Api.Tests.TestData.MasterDataTestData;
using static TireScheduler.Api.Tests.TestData.OrderTestData;
using static TireScheduler.Api.Tests.TestData.PlantTime;
using static TireScheduler.Api.Tests.TestData.ProgressTestData;
using static TireScheduler.Api.Tests.TestData.SchedulingTestData;

namespace TireScheduler.Api.Tests.Concurrency;

// Public-boundary concurrency and deterministic-seed chaos tests exercising domain invariants
// under parallel HTTP writes without coupling to internal locking or DbContext implementations.
public sealed class ConcurrentOperationsTests(PostgresFixture postgres) : IAsyncDisposable
{
    private static readonly DateTimeOffset Now = Berlin(20, 12);
    private readonly SchedulerApiFixture api = SchedulerApiFixture.ForEachTest(postgres, clock: new FakeTimeProvider(Now));

    public ValueTask DisposeAsync() => api.DisposeAsync();

    [Fact]
    public async Task Concurrent_product_delete_and_order_create_never_leave_orphaned_orders_or_500()
    {
        using ApiSession admin = await api.Factory.SignInAsRoleAsync(UserRole.Admin);
        using ApiSession planner = await api.Factory.SignInAsRoleAsync(UserRole.Planner);

        for (int round = 0; round < 5; round++)
        {
            int productId = await CreateRoutedProductAsync(admin, $"RACE-P-{round}");
            string orderNo = $"SO-RACE-P-{round}";

            Task<HttpResponseMessage> deleteTask = admin.DeleteAsync($"{ProductsPath}/{productId}");
            Task<HttpResponseMessage> createTask = planner.PostAsync(OrdersPath, NewOrder(orderNo, productId));
            HttpResponseMessage[] responses = await Task.WhenAll(deleteTask, createTask);

            Assert.All(responses, r => Assert.True((int)r.StatusCode < 500, $"Unexpected {(int)r.StatusCode}"));
            bool productDeleted = responses[0].StatusCode == HttpStatusCode.NoContent;
            bool orderCreated = responses[1].StatusCode == HttpStatusCode.Created;
            // Cannot both succeed: either product was deleted first (create fails 400) or order was created first (delete fails 409).
            Assert.False(productDeleted && orderCreated, "Product delete and order create must not both succeed.");

            HttpResponseMessage productGet = await admin.GetAsync($"{ProductsPath}/{productId}");
            Assert.Equal(productDeleted ? HttpStatusCode.NotFound : HttpStatusCode.OK, productGet.StatusCode);
        }
    }

    [Fact]
    public async Task Concurrent_resource_type_delete_and_machine_create_preserve_referential_integrity()
    {
        using ApiSession adminA = await api.Factory.SignInAsRoleAsync(UserRole.Admin);
        using ApiSession adminB = await api.Factory.SignInAsRoleAsync(UserRole.Admin);

        for (int round = 0; round < 5; round++)
        {
            int typeId = await CreateResourceTypeAsync(adminA, $"Race Type {round}");

            Task<HttpResponseMessage> deleteTask = adminA.DeleteAsync($"{ResourceTypesPath}/{typeId}");
            Task<HttpResponseMessage> createTask = adminB.PostAsync(ResourcesPath, new { name = $"Race Machine {round}", resourceTypeId = typeId });
            HttpResponseMessage[] responses = await Task.WhenAll(deleteTask, createTask);

            Assert.All(responses, r => Assert.True((int)r.StatusCode < 500, $"Unexpected {(int)r.StatusCode}"));
            bool typeDeleted = responses[0].StatusCode == HttpStatusCode.NoContent;
            bool machineCreated = responses[1].StatusCode == HttpStatusCode.Created;
            Assert.False(typeDeleted && machineCreated, "Resource type delete and machine create must not both succeed.");
        }
    }

    [Fact]
    public async Task Concurrent_sign_out_and_failed_sign_ins_never_500_and_invalidate_session()
    {
        const string email = "concurrent-signout@plant.test";
        await api.Factory.EnsureUserAsync(email, UserRole.Viewer);
        using ApiSession signedIn = await api.Factory.SignInAsync(email, SchedulerApiFactory.UserPassword);
        string oldCookie = signedIn.CookieHeader;
        using ApiSession attacker1 = api.Factory.NewSession();
        using ApiSession attacker2 = api.Factory.NewSession();

        HttpResponseMessage[] responses = await Task.WhenAll(
            signedIn.SignOutAsync(),
            attacker1.SignInAsync(email, "Wrong-Pass-1"),
            attacker2.SignInAsync(email, "Wrong-Pass-2"));

        Assert.Equal(HttpStatusCode.NoContent, responses[0].StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, responses[1].StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, responses[2].StatusCode);

        HttpResponseMessage afterSignOut = await signedIn.SendAsync(HttpMethod.Get, "/api/v1/me", cookieHeader: oldCookie);
        Assert.Equal(HttpStatusCode.Unauthorized, afterSignOut.StatusCode);
    }

    [Fact]
    public async Task Concurrent_unavailability_update_and_delete_never_500()
    {
        using ApiSession admin = await api.Factory.SignInAsRoleAsync(UserRole.Admin);
        int typeId = await CreateResourceTypeAsync(admin, "Unavail Race Type");
        int resourceId = await CreateResourceAsync(admin, "Unavail Race Press", typeId);
        using ApiSession plannerA = await api.Factory.SignInAsRoleAsync(UserRole.Planner);
        using ApiSession plannerB = await api.Factory.SignInAsRoleAsync(UserRole.Planner);

        for (int round = 0; round < 5; round++)
        {
            int unavailabilityId = await CreateUnavailabilityAsync(plannerA, resourceId, Unavailability("Breakdown", Berlin(17, 6 + round), end: null));
            string path = UnavailabilityPath(resourceId, unavailabilityId);

            HttpResponseMessage[] responses = await Task.WhenAll(
                plannerA.PutAsync(path, Unavailability("Breakdown", Berlin(17, 6 + round), Berlin(17, 8 + round))),
                plannerB.DeleteAsync(path));

            Assert.All(responses, r => Assert.True((int)r.StatusCode < 500, $"Unexpected {(int)r.StatusCode}"));
            Assert.Equal(HttpStatusCode.NoContent, responses[1].StatusCode);
            Assert.Contains(responses[0].StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.NotFound });
        }
    }

    [Fact]
    public async Task Deterministic_seed_parallel_scheduling_chaos_preserves_domain_invariants()
    {
        TestPlant plant = await CreatePlantAsync(api.Factory, "CHAOS");
        using ApiSession plannerA = await api.Factory.SignInAsRoleAsync(UserRole.Planner);
        using ApiSession plannerB = await api.Factory.SignInAsRoleAsync(UserRole.Planner);
        using ApiSession admin = await api.Factory.SignInAsRoleAsync(UserRole.Admin);

        // Seed 6 orders so parallel workers contend on the same machines, orders, and calendar.
        List<(int OrderId, int BuildLot, int CureLot)> orders = [];
        for (int i = 0; i < 6; i++)
        {
            JsonElement order = await CreateOrderAsync(plannerA, NewOrder($"SO-CHAOS-{i}", plant.ProductId, quantity: LotQuantity));
            int[] lots = LotIds(order);
            orders.Add((order.GetProperty("id").GetInt32(), lots[0], lots[1]));
        }

        Random rng = new(20261226);
        int[] presses = [plant.Press1, plant.Press2];
        DateTimeOffset[] candidateStarts =
        [
            Berlin(16, 8),
            Berlin(16, 10),
            Berlin(16, 12),
            Berlin(16, 14),
            Berlin(17, 8),
            Berlin(17, 12),
        ];

        // Wave 1: concurrent placements & progress starts on the same orders and machines.
        List<Task<HttpResponseMessage>> wave1 = [];
        for (int step = 0; step < 18; step++)
        {
            ApiSession session = step % 2 == 0 ? plannerA : plannerB;
            (int orderId, int buildLot, int cureLot) = orders[rng.Next(orders.Count)];
            DateTimeOffset start = candidateStarts[rng.Next(candidateStarts.Length)];
            int action = rng.Next(4);
            wave1.Add(action switch
            {
                0 => session.PutAsync(PlacementPath(LiveVersion, buildLot), Placement(plant.Builder1, start)),
                1 => session.PutAsync(PlacementPath(LiveVersion, cureLot), Placement(presses[rng.Next(presses.Length)], start)),
                2 => session.PutAsync(ProgressPath(buildLot), ProgressBody(Berlin(16, 8))),
                _ => session.PostAsync($"{OrderPath(orderId)}/cancel"),
            });
        }

        HttpResponseMessage[] wave1Results = await Task.WhenAll(wave1);
        Assert.All(wave1Results, r => Assert.True((int)r.StatusCode < 500, $"Wave 1 returned {(int)r.StatusCode}"));

        // Wave 2: concurrent holiday add + scenario create + timeline reads while placements exist.
        HttpResponseMessage[] wave2Results = await Task.WhenAll(
            admin.PostAsync(HolidaysPath, new { date = "2026-11-23", name = "Chaos Holiday" }),
            plannerA.PostAsync("/api/v1/versions", new { name = "Chaos Scenario" }),
            plannerB.GetAsync(TimelinePath(LiveVersion, "from=2026-11-16&to=2026-11-25")));
        Assert.All(wave2Results, r => Assert.True((int)r.StatusCode < 500, $"Wave 2 returned {(int)r.StatusCode}"));

        // Invariant check: no two placements on the same machine overlap in live timeline.
        JsonElement timeline = await plannerA.GetJsonAsync(TimelinePath(LiveVersion, "from=2026-11-16&to=2026-11-26"));
        foreach (JsonElement resource in timeline.GetProperty("resourceTypes").EnumerateArray().SelectMany(rt => rt.GetProperty("resources").EnumerateArray()))
        {
            (DateTimeOffset Start, DateTimeOffset End)[] spans =
            [
                .. resource.GetProperty("placements").EnumerateArray()
                    .Select(p => (p.GetProperty("plannedStart").GetDateTimeOffset(), p.GetProperty("plannedEnd").GetDateTimeOffset()))
                    .OrderBy(s => s.Item1),
            ];
            for (int i = 1; i < spans.Length; i++)
            {
                Assert.True(spans[i].Start >= spans[i - 1].End, $"Overlapping placements detected on resource {resource.GetProperty("id").GetInt32()}.");
            }
        }

        // Invariant check: every cancelled order has zero unstarted live placements.
        JsonElement[] livePlacements = await TimelinePlacementsAsync(plannerA, LiveVersion);
        foreach ((int orderId, int buildLot, int cureLot) in orders)
        {
            JsonElement detail = await plannerA.GetJsonAsync(OrderPath(orderId));
            if (detail.GetProperty("status").GetString() == "Cancelled")
            {
                foreach (int lotId in new[] { buildLot, cureLot })
                {
                    JsonElement lot = Lot(detail, lotId);
                    if (lot.GetProperty("actualStart").ValueKind == JsonValueKind.Null)
                    {
                        Assert.DoesNotContain(livePlacements, p => p.GetProperty("lotId").GetInt32() == lotId);
                    }
                }
            }
        }
    }
}
