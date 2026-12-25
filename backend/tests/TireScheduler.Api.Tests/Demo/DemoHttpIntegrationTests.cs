using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TireScheduler.Api.Demo;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Api.Security;

namespace TireScheduler.Api.Tests.Demo;

public sealed class DemoHttpIntegrationTests(PostgresFixture postgres)
{
    private sealed class FixedTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    [Fact]
    public async Task Demo_http_sandbox_cookie_isolation_filters_timeline_validation_and_readonly_master_data()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string connectionString = postgres.NewDatabaseConnectionString();
        FixedTimeProvider clock = new(new DateTimeOffset(2026, 11, 16, 6, 0, 0, TimeSpan.Zero));
        await using SchedulerApiFactory factory = new(connectionString, clock: clock, demoEnabled: true);

        using HttpClient visitorA = factory.NewCookieKeepingClient();
        using HttpClient visitorB = factory.NewCookieKeepingClient();

        // 1. Start demo session -> sets HttpOnly SameSite=Lax cookie.
        (string csrfHeaderA, string csrfA) = await GetCsrfTokenAsync(visitorA, ct);
        using HttpRequestMessage startReqA = new(HttpMethod.Post, "/api/v1/demo/session");
        startReqA.Headers.Add(csrfHeaderA, csrfA);
        HttpResponseMessage startA = await visitorA.SendAsync(startReqA, ct);
        Assert.Equal(HttpStatusCode.OK, startA.StatusCode);
        string setCookie = Assert.Single(startA.Headers.GetValues("Set-Cookie"), c => c.StartsWith(DemoOptions.CookieName + "=", StringComparison.Ordinal));
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", setCookie, StringComparison.OrdinalIgnoreCase);

        (string csrfHeaderB, string csrfB) = await GetCsrfTokenAsync(visitorB, ct);
        using HttpRequestMessage startReqB = new(HttpMethod.Post, "/api/v1/demo/session");
        startReqB.Headers.Add(csrfHeaderB, csrfB);
        HttpResponseMessage startB = await visitorB.SendAsync(startReqB, ct);
        Assert.Equal(HttpStatusCode.OK, startB.StatusCode);

        // Refresh CSRF token for visitorA after session start.
        (csrfHeaderA, csrfA) = await GetCsrfTokenAsync(visitorA, ct);

        // 2. GET /api/v1/products/{id} works in Demo Mode (not 401).
        JsonElement products = await visitorA.GetFromJsonAsync<JsonElement>("/api/v1/products", ct);
        int firstProductId = products[0].GetProperty("id").GetInt32();
        HttpResponseMessage productRes = await visitorA.GetAsync($"/api/v1/products/{firstProductId}", ct);
        Assert.Equal(HttpStatusCode.OK, productRes.StatusCode);

        // 3. GET /api/v1/resources honors resourceTypeId and isActive query filters.
        JsonElement allResources = await visitorA.GetFromJsonAsync<JsonElement>("/api/v1/resources", ct);
        int firstTypeId = allResources[0].GetProperty("resourceType").GetProperty("id").GetInt32();
        JsonElement filteredResources = await visitorA.GetFromJsonAsync<JsonElement>($"/api/v1/resources?resourceTypeId={firstTypeId}&isActive=true", ct);
        Assert.True(filteredResources.GetArrayLength() > 0);
        Assert.True(filteredResources.GetArrayLength() < allResources.GetArrayLength());
        foreach (JsonElement r in filteredResources.EnumerateArray())
        {
            Assert.Equal(firstTypeId, r.GetProperty("resourceType").GetProperty("id").GetInt32());
            Assert.True(r.GetProperty("isActive").GetBoolean());
        }

        // 4. GET /api/v1/versions/live/timeline honors from & to (1-day zoom) and rejects reversed/extreme ranges.
        HttpResponseMessage dayTimelineRes = await visitorA.GetAsync("/api/v1/versions/live/timeline?from=2026-11-16&to=2026-11-16", ct);
        Assert.Equal(HttpStatusCode.OK, dayTimelineRes.StatusCode);
        JsonElement dayTimeline = await dayTimelineRes.Content.ReadFromJsonAsync<JsonElement>(ct);
        DateTimeOffset tlStart = dayTimeline.GetProperty("start").GetDateTimeOffset();
        DateTimeOffset tlEnd = dayTimeline.GetProperty("end").GetDateTimeOffset();
        Assert.Equal(TimeSpan.FromHours(24), tlEnd - tlStart);

        HttpResponseMessage badTimelineRes = await visitorA.GetAsync("/api/v1/versions/live/timeline?from=2026-11-20&to=2026-11-16", ct);
        Assert.Equal(HttpStatusCode.BadRequest, badTimelineRes.StatusCode);

        // 5. Master-data writes are blocked with 403 (even mixed-case paths).
        using HttpRequestMessage createProductReq = new(HttpMethod.Post, "/api/v1/Products")
        {
            Content = new StringContent("""{"code":"X1","name":"X1"}""", Encoding.UTF8, "application/json"),
        };
        createProductReq.Headers.Add(csrfHeaderA, csrfA);
        HttpResponseMessage masterWriteRes = await visitorA.SendAsync(createProductReq, ct);
        Assert.Equal(HttpStatusCode.Forbidden, masterWriteRes.StatusCode);

        // 6. Malformed JSON returns 400 request.malformed (not 500), and extreme dueDate / excessive quantity return 400 without partial state.
        using HttpRequestMessage malformedReq = new(HttpMethod.Post, "/api/v1/orders")
        {
            Content = new StringContent("{not valid json", Encoding.UTF8, "application/json"),
        };
        malformedReq.Headers.Add(csrfHeaderA, csrfA);
        HttpResponseMessage malformedRes = await visitorA.SendAsync(malformedReq, ct);
        Assert.Equal(HttpStatusCode.BadRequest, malformedRes.StatusCode);

        JsonElement ordersBefore = await visitorA.GetFromJsonAsync<JsonElement>("/api/v1/orders", ct);
        int countBefore = ordersBefore.GetProperty("totalCount").GetInt32();

        using HttpRequestMessage badDateReq = new(HttpMethod.Post, "/api/v1/orders")
        {
            Content = JsonContent.Create(new
            {
                orderNo = "BAD-DATE",
                customerName = "Test",
                productId = firstProductId,
                quantity = 10,
                dueDate = "9999-12-31",
                priority = "Normal",
            }),
        };
        badDateReq.Headers.Add(csrfHeaderA, csrfA);
        HttpResponseMessage badDateRes = await visitorA.SendAsync(badDateReq, ct);
        Assert.Equal(HttpStatusCode.BadRequest, badDateRes.StatusCode);

        using HttpRequestMessage hugeQtyReq = new(HttpMethod.Post, "/api/v1/orders")
        {
            Content = JsonContent.Create(new
            {
                orderNo = "HUGE-QTY",
                customerName = "Test",
                productId = firstProductId,
                quantity = 400_000_000,
                dueDate = "2026-12-01",
                priority = "Normal",
            }),
        };
        hugeQtyReq.Headers.Add(csrfHeaderA, csrfA);
        HttpResponseMessage hugeQtyRes = await visitorA.SendAsync(hugeQtyReq, ct);
        Assert.Equal(HttpStatusCode.BadRequest, hugeQtyRes.StatusCode);

        JsonElement ordersAfterInvalid = await visitorA.GetFromJsonAsync<JsonElement>("/api/v1/orders", ct);
        Assert.Equal(countBefore, ordersAfterInvalid.GetProperty("totalCount").GetInt32());

        // 7. Creating an order in visitorA is isolated from visitorB and writes zero rows to PostgreSQL.
        using HttpRequestMessage createOrderReq = new(HttpMethod.Post, "/api/v1/orders")
        {
            Content = JsonContent.Create(new
            {
                orderNo = "DEMO-ISO-1",
                customerName = "Isolation Tires",
                productId = firstProductId,
                quantity = 20,
                dueDate = "2026-12-10",
                priority = "Normal",
            }),
        };
        createOrderReq.Headers.Add(csrfHeaderA, csrfA);
        HttpResponseMessage createdRes = await visitorA.SendAsync(createOrderReq, ct);
        Assert.Equal(HttpStatusCode.Created, createdRes.StatusCode);

        JsonElement ordersA = await visitorA.GetFromJsonAsync<JsonElement>("/api/v1/orders", ct);
        JsonElement ordersB = await visitorB.GetFromJsonAsync<JsonElement>("/api/v1/orders", ct);
        Assert.Equal(countBefore + 1, ordersA.GetProperty("totalCount").GetInt32());
        Assert.Equal(countBefore, ordersB.GetProperty("totalCount").GetInt32());

        // 8. /versions/live delete returns 409 (not 401).
        using HttpRequestMessage deleteLiveReq = new(HttpMethod.Delete, "/api/v1/versions/live");
        deleteLiveReq.Headers.Add(csrfHeaderA, csrfA);
        HttpResponseMessage deleteLiveRes = await visitorA.SendAsync(deleteLiveReq, ct);
        Assert.Equal(HttpStatusCode.Conflict, deleteLiveRes.StatusCode);

        // 9. Extreme page number in order pagination returns graceful empty page (not 500).
        HttpResponseMessage overflowPageRes = await visitorA.GetAsync("/api/v1/orders?page=100000000&pageSize=200", ct);
        Assert.Equal(HttpStatusCode.OK, overflowPageRes.StatusCode);
        JsonElement overflowPage = await overflowPageRes.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Empty(overflowPage.GetProperty("items").EnumerateArray());

        // 10. PostgreSQL orders table remains completely empty.
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        OrdersDbContext ordersDb = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
        Assert.Empty(ordersDb.Orders.ToList());
    }

    [Fact]
    public async Task Live_orders_pagination_overflow_returns_empty_page()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string connectionString = postgres.NewDatabaseConnectionString();
        FixedTimeProvider clock = new(new DateTimeOffset(2026, 11, 16, 6, 0, 0, TimeSpan.Zero));
        await using SchedulerApiFactory factory = new(connectionString, clock: clock);
        using ApiSession admin = await factory.SignInAsRoleAsync(UserRole.Admin);

        // Overflow page without derived filters -> 200 empty page (no Postgres negative OFFSET 500).
        HttpResponseMessage rawOverflow = await admin.GetAsync("/api/v1/orders?page=100000000&pageSize=200");
        Assert.Equal(HttpStatusCode.OK, rawOverflow.StatusCode);
        JsonElement rawBody = await rawOverflow.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Empty(rawBody.GetProperty("items").EnumerateArray());

        // Overflow page with derived status filter -> 200 empty page (not page 1).
        HttpResponseMessage derivedOverflow = await admin.GetAsync("/api/v1/orders?page=100000000&pageSize=200&status=Pending");
        Assert.Equal(HttpStatusCode.OK, derivedOverflow.StatusCode);
        JsonElement derivedBody = await derivedOverflow.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Empty(derivedBody.GetProperty("items").EnumerateArray());
    }

    private static async Task<(string HeaderName, string Token)> GetCsrfTokenAsync(HttpClient client, CancellationToken ct)
    {
        HttpResponseMessage res = await client.GetAsync("/api/v1/auth/antiforgery-token", ct);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        JsonElement body = await res.Content.ReadFromJsonAsync<JsonElement>(ct);
        return (body.GetProperty("headerName").GetString()!, body.GetProperty("token").GetString()!);
    }
}
