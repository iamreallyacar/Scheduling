using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using TireScheduler.Api.Security;

namespace TireScheduler.Api.Tests;

public sealed class SchedulerApiFactory(
    string? connectionString,
    bool withFirstAdminSettings = true,
    TimeProvider? clock = null,
    bool cookiesRequireHttps = true,
    string? plantTimeZone = SchedulerApiFactory.DefaultPlantTimeZone,
    Action<IServiceCollection>? replaceServices = null,
    string? webRootPath = null,
    bool demoEnabled = false)
    : WebApplicationFactory<Program>
{
   // The plant time zone.
    public const string DefaultPlantTimeZone = "Europe/Berlin";
    public const string AdminEmail = "admin@plant.test";
    public const string AdminPassword = "First-Admin-1";
    public const string UserPassword = "Some-User-1";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        if (connectionString is not null)
        {
            builder.UseSetting("ConnectionStrings:Scheduler", connectionString);
        }

        if (withFirstAdminSettings)
        {
            builder.UseSetting("Auth:FirstAdmin:Email", AdminEmail);
            builder.UseSetting("Auth:FirstAdmin:Password", AdminPassword);
        }

        builder.UseSetting("Security:CookiesRequireHttps", cookiesRequireHttps.ToString());
        builder.UseSetting("Demo:Enabled", demoEnabled.ToString());
        if (plantTimeZone is not null)
        {
            builder.UseSetting("Plant:TimeZone", plantTimeZone);
        }

        if (clock is not null)
        {
            builder.ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton(clock)));
        }

        if (replaceServices is not null)
        {
            builder.ConfigureTestServices(replaceServices);
        }

        if (webRootPath is not null)
        {
            builder.UseWebRoot(webRootPath);
        }
    }

    // A browser-like client with no session yet. https by default, as in production, where
    // the cookies are marked Secure.
    internal ApiSession NewSession(bool overHttps = true) =>
        new(CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(overHttps ? "https://localhost" : "http://localhost"),
            HandleCookies = false,
            AllowAutoRedirect = false,
        }));

    // A client that keeps its cookies itself, as a program outside the browser does (the plant loader).
    internal HttpClient NewCookieKeepingClient() =>
        CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });

    internal async Task<ApiSession> SignInAsync(string email, string password)
    {
        ApiSession session = NewSession();
        HttpResponseMessage response = await session.SignInAsync(email, password);
        Assert.True(response.IsSuccessStatusCode, $"Sign-in of {email} failed with {response.StatusCode}.");
        return session;
    }

    // Signs in as the first Admin, or as a user of the given role that is created when missing.
    internal async Task<ApiSession> SignInAsRoleAsync(UserRole role)
    {
        if (role == UserRole.Admin)
        {
            return await SignInAsync(AdminEmail, AdminPassword);
        }

        string email = $"test-{role}@plant.test";
        await EnsureUserAsync(email, role);
        return await SignInAsync(email, UserPassword);
    }

    // There is no user management API in v1, so tests seed additional role users into auth."AspNetUsers".
    internal async Task EnsureUserAsync(string email, UserRole role, bool isActive = true)
    {
        NpgsqlDataSource dataSource = Services.GetRequiredService<NpgsqlDataSource>();
        string normalized = email.ToUpperInvariant();
        string passwordHash = new PasswordHasher<object>().HashPassword(new object(), UserPassword);
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(TestContext.Current.CancellationToken);
        await using NpgsqlCommand command = new(
            """
            INSERT INTO auth."AspNetUsers"
                ("Name", "Role", "IsActive", "UserName", "NormalizedUserName", "Email", "NormalizedEmail",
                 "EmailConfirmed", "PasswordHash", "SecurityStamp", "ConcurrencyStamp",
                 "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
            SELECT @name, @role, @isActive, @email, @normalized, @email, @normalized,
                   false, @passwordHash, @securityStamp, @concurrencyStamp,
                   false, false, true, 0
            WHERE NOT EXISTS (SELECT 1 FROM auth."AspNetUsers" WHERE "NormalizedUserName" = @normalized);
            """,
            connection);
        command.Parameters.AddWithValue("name", $"Test {role}");
        command.Parameters.AddWithValue("role", role.ToString());
        command.Parameters.AddWithValue("isActive", isActive);
        command.Parameters.AddWithValue("email", email);
        command.Parameters.AddWithValue("normalized", normalized);
        command.Parameters.AddWithValue("passwordHash", passwordHash);
        command.Parameters.AddWithValue("securityStamp", Guid.NewGuid().ToString("N").ToUpperInvariant());
        command.Parameters.AddWithValue("concurrencyStamp", Guid.NewGuid().ToString());
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
