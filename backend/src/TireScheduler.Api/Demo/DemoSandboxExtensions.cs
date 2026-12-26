using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using TireScheduler.Api.Database;
using TireScheduler.Api.Errors;
using TireScheduler.Api.Security;

namespace TireScheduler.Api.Demo;

public static class DemoSandboxExtensions
{
    private const string DemoAuthScheme = "DemoSandbox";

    // Uses NameIdentifier + Role without ClaimTypes.Name so antiforgery tokens issued before or
    // after starting a demo session stay valid while UserManager.GetUserAsync resolves Demo Planner.
    private static readonly ClaimsPrincipal DemoPrincipal = new(
        new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, DemoPlantTemplate.DemoUserId.ToString(CultureInfo.InvariantCulture)),
                new Claim(ClaimTypes.Role, UserRole.Planner.ToString()),
            ],
            authenticationType: DemoAuthScheme));

    public static IServiceCollection AddDemoSandbox(this IServiceCollection services)
    {
        services.AddOptions<DemoOptions>()
            .BindConfiguration(DemoOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<DemoOptions>, DemoOptionsValidator>();
        services.AddSingleton<DemoPlantTemplate>();
        services.AddSingleton<DemoSandboxStore>();
        return services;
    }

    private static bool IsRealAuthenticatedUser(HttpContext context) =>
        context.User.Identity?.IsAuthenticated == true
        && !string.Equals(context.User.Identity.AuthenticationType, DemoAuthScheme, StringComparison.Ordinal);

    // Binds unauthenticated /api/v1/* requests with a valid demo cookie to the visitor's isolated
    // in-memory SQLite database, synthetic Planner principal, and virtual clock, then lets the
    // real ASP.NET Core authorization, antiforgery, validation, and module endpoints run unchanged.
    public static IApplicationBuilder UseDemoSandbox(this IApplicationBuilder app) =>
        app.Use(async (HttpContext context, RequestDelegate next) =>
        {
            DemoOptions options = context.RequestServices.GetRequiredService<IOptions<DemoOptions>>().Value;
            if (!options.Enabled || IsRealAuthenticatedUser(context))
            {
                await next(context);
                return;
            }

            if (context.Request.Path.StartsWithSegments("/api/v1/health")
                || context.Request.Path.StartsWithSegments("/api/v1/auth/sign-in")
                || context.Request.Path.StartsWithSegments("/api/v1/auth/sign-out"))
            {
                await next(context);
                return;
            }

            if (!context.Request.Cookies.TryGetValue(DemoOptions.CookieName, out string? cookieId))
            {
                await next(context);
                return;
            }

            DemoSandboxStore store = context.RequestServices.GetRequiredService<DemoSandboxStore>();
            DemoSandbox? sandbox = store.TryGet(cookieId);
            if (sandbox is null)
            {
                await next(context);
                return;
            }

            // Antiforgery token issuance and /api/v1/demo/* endpoints only need DemoPrincipal so
            // CSRF tokens match operational endpoints; Demo endpoints manage their own locking.
            if (context.Request.Path.StartsWithSegments("/api/v1/auth/antiforgery-token")
                || context.Request.Path.StartsWithSegments("/api/v1/demo"))
            {
                context.User = DemoPrincipal;
                await next(context);
                return;
            }

            TimeProvider realClock = context.RequestServices.GetRequiredService<TimeProvider>();
            CancellationToken ct = context.RequestAborted;

            await sandbox.Lock.WaitAsync(ct);
            try
            {
                context.RequestServices.GetRequiredService<SchedulerDatabaseSession>().UseSqlite(sandbox.Connection);
                context.User = DemoPrincipal;

                DateTimeOffset realNow = realClock.GetUtcNow();
                DateTimeOffset virtualNow = sandbox.Clock.Advance(realNow);

                using IDisposable clockOverride = RequestTimeProvider.BeginOverride(virtualNow);
                await DemoSimulation.AdvanceToAsync(context.RequestServices, virtualNow, ct);
                await sandbox.EventDirector.AdvanceAsync(context.RequestServices, sandbox.Clock, virtualNow, realNow, ct);

                await next(context);

                if (!HttpMethods.IsGet(context.Request.Method)
                    && !HttpMethods.IsHead(context.Request.Method)
                    && !HttpMethods.IsOptions(context.Request.Method)
                    && !HttpMethods.IsTrace(context.Request.Method)
                    && context.Response.StatusCode < 400)
                {
                    await sandbox.EventDirector.ReconcileConflictsAsync(context.RequestServices, sandbox.Clock, ct);
                }
            }
            finally
            {
                sandbox.Lock.Release();
            }
        });

    public static void MapDemoEndpoints(this RouteGroupBuilder api)
    {
        RouteGroupBuilder demo = api.MapGroup("/demo").WithTags("Demo");
        demo.MapGet("/status", GetStatusAsync).WithName("GetDemoStatus").AllowAnonymous();
        demo.MapPost("/session", StartSessionAsync).WithName("StartDemoSession").AllowAnonymous();
        demo.MapPost("/reset", ResetSessionAsync).WithName("ResetDemoSession").AllowAnonymous();
        demo.MapPost("/exit", ExitSession).WithName("ExitDemoSession").AllowAnonymous();
        demo.MapPut("/clock", UpdateClockAsync).WithName("UpdateDemoClock").AllowAnonymous();
        demo.MapPost("/conflicts/auto-reschedule", AutoRescheduleConflictsAsync).WithName("AutoRescheduleDemoConflicts").AllowAnonymous();
        demo.MapPost("/conflicts/fix-manually", FixConflictsManuallyAsync).WithName("FixDemoConflictsManually").AllowAnonymous();
    }

    private static async Task<Ok<DemoStatusResponse>> GetStatusAsync(
        HttpContext httpContext,
        IOptions<DemoOptions> options,
        DemoSandboxStore store,
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        DemoOptions opts = options.Value;
        if (!opts.Enabled)
        {
            return TypedResults.Ok(new DemoStatusResponse
            {
                Enabled = false,
                Active = false,
                IdleTimeoutMinutes = Math.Max(1, opts.IdleTimeoutMinutes),
                MaxSessions = Math.Max(1, opts.MaxSessions),
                ExpiresAt = null,
                Clock = null,
            });
        }

        httpContext.Request.Cookies.TryGetValue(DemoOptions.CookieName, out string? cookieId);
        DemoSandbox? sandbox = IsRealAuthenticatedUser(httpContext) ? null : store.TryGet(cookieId);
        return TypedResults.Ok(await BuildStatusAsync(opts, store, scopeFactory, sandbox, timeProvider.GetUtcNow(), cancellationToken));
    }

    private static async Task<Ok<DemoStatusResponse>> StartSessionAsync(
        HttpContext httpContext,
        IOptions<DemoOptions> options,
        IOptions<CookieSecurityOptions> cookieSecurity,
        DemoSandboxStore store,
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        DemoOptions opts = options.Value;
        if (!opts.Enabled || IsRealAuthenticatedUser(httpContext))
        {
            throw ApiProblemException.NotFound("Demo mode is not enabled.");
        }

        httpContext.Request.Cookies.TryGetValue(DemoOptions.CookieName, out string? existingId);
        DemoSandbox sandbox = await store.GetOrCreateAsync(existingId, cancellationToken);
        SetDemoCookie(httpContext, sandbox.Id, cookieSecurity.Value);
        return TypedResults.Ok(await BuildStatusAsync(opts, store, scopeFactory, sandbox, timeProvider.GetUtcNow(), cancellationToken));
    }

    private static async Task<Ok<DemoStatusResponse>> ResetSessionAsync(
        HttpContext httpContext,
        IOptions<DemoOptions> options,
        IOptions<CookieSecurityOptions> cookieSecurity,
        DemoSandboxStore store,
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        DemoOptions opts = options.Value;
        if (!opts.Enabled || IsRealAuthenticatedUser(httpContext))
        {
            throw ApiProblemException.NotFound("Demo mode is not enabled.");
        }

        httpContext.Request.Cookies.TryGetValue(DemoOptions.CookieName, out string? existingId);
        DemoSandbox sandbox = await store.ResetAsync(existingId, cancellationToken);
        SetDemoCookie(httpContext, sandbox.Id, cookieSecurity.Value);
        return TypedResults.Ok(await BuildStatusAsync(opts, store, scopeFactory, sandbox, timeProvider.GetUtcNow(), cancellationToken));
    }

    private static async Task<Ok<DemoStatusResponse>> UpdateClockAsync(
        HttpContext httpContext,
        UpdateDemoClockRequest request,
        IOptions<DemoOptions> options,
        DemoSandboxStore store,
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        DemoOptions opts = options.Value;
        if (!opts.Enabled)
        {
            throw ApiProblemException.NotFound("Demo mode is not enabled.");
        }

        if (IsRealAuthenticatedUser(httpContext))
        {
            throw ApiProblemException.NotFound("No active demo sandbox.");
        }

        httpContext.Request.Cookies.TryGetValue(DemoOptions.CookieName, out string? existingId);
        DemoSandbox? sandbox = store.TryGet(existingId);
        if (sandbox is null)
        {
            throw ApiProblemException.NotFound("No active demo sandbox.");
        }

        DateTimeOffset realNow = timeProvider.GetUtcNow();
        await sandbox.Lock.WaitAsync(cancellationToken);
        try
        {
            DateTimeOffset virtualNow = sandbox.Clock.Update(realNow, request.Speed, request.InteractionPaused);
            if (request.AutoPilot is { } autoPilot)
            {
                sandbox.EventDirector.ClearEventPauseOnAutoPilotToggle(sandbox.Clock, autoPilot, realNow);
            }

            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SchedulerDatabaseSession>().UseSqlite(sandbox.Connection);
            using IDisposable clockOverride = RequestTimeProvider.BeginOverride(virtualNow);
            await DemoSimulation.AdvanceToAsync(scope.ServiceProvider, virtualNow, cancellationToken);
            await sandbox.EventDirector.AdvanceAsync(scope.ServiceProvider, sandbox.Clock, virtualNow, realNow, cancellationToken);
        }
        finally
        {
            sandbox.Lock.Release();
        }

        return TypedResults.Ok(await BuildStatusAsync(opts, store, scopeFactory, sandbox, realNow, cancellationToken));
    }

    private static async Task<Ok<DemoStatusResponse>> AutoRescheduleConflictsAsync(
        HttpContext httpContext,
        IOptions<DemoOptions> options,
        DemoSandboxStore store,
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        DemoOptions opts = options.Value;
        if (!opts.Enabled || IsRealAuthenticatedUser(httpContext))
        {
            throw ApiProblemException.NotFound("No active demo sandbox.");
        }

        httpContext.Request.Cookies.TryGetValue(DemoOptions.CookieName, out string? existingId);
        DemoSandbox? sandbox = store.TryGet(existingId);
        if (sandbox is null)
        {
            throw ApiProblemException.NotFound("No active demo sandbox.");
        }

        DateTimeOffset realNow = timeProvider.GetUtcNow();
        await sandbox.Lock.WaitAsync(cancellationToken);
        try
        {
            DateTimeOffset virtualNow = sandbox.Clock.Advance(realNow);
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<SchedulerDatabaseSession>().UseSqlite(sandbox.Connection);
            using IDisposable clockOverride = RequestTimeProvider.BeginOverride(virtualNow);
            await DemoSimulation.AdvanceToAsync(scope.ServiceProvider, virtualNow, cancellationToken);
            await sandbox.EventDirector.AdvanceAsync(scope.ServiceProvider, sandbox.Clock, virtualNow, realNow, cancellationToken);
            await sandbox.EventDirector.AutoRescheduleAsync(scope.ServiceProvider, sandbox.Clock, virtualNow, resumeClock: true, cancellationToken);
        }
        finally
        {
            sandbox.Lock.Release();
        }

        return TypedResults.Ok(await BuildStatusAsync(opts, store, scopeFactory, sandbox, realNow, cancellationToken));
    }

    private static async Task<Ok<DemoStatusResponse>> FixConflictsManuallyAsync(
        HttpContext httpContext,
        IOptions<DemoOptions> options,
        DemoSandboxStore store,
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        DemoOptions opts = options.Value;
        if (!opts.Enabled || IsRealAuthenticatedUser(httpContext))
        {
            throw ApiProblemException.NotFound("No active demo sandbox.");
        }

        httpContext.Request.Cookies.TryGetValue(DemoOptions.CookieName, out string? existingId);
        DemoSandbox? sandbox = store.TryGet(existingId);
        if (sandbox is null)
        {
            throw ApiProblemException.NotFound("No active demo sandbox.");
        }

        DateTimeOffset realNow = timeProvider.GetUtcNow();
        await sandbox.Lock.WaitAsync(cancellationToken);
        try
        {
            sandbox.EventDirector.DismissForManualFix(sandbox.Clock);
        }
        finally
        {
            sandbox.Lock.Release();
        }

        return TypedResults.Ok(await BuildStatusAsync(opts, store, scopeFactory, sandbox, realNow, cancellationToken));
    }

    private static NoContent ExitSession(
        HttpContext httpContext,
        IOptions<CookieSecurityOptions> cookieSecurity,
        DemoSandboxStore store)
    {
        httpContext.Request.Cookies.TryGetValue(DemoOptions.CookieName, out string? existingId);
        store.Remove(existingId);
        httpContext.Response.Cookies.Delete(DemoOptions.CookieName, CookieOptions(cookieSecurity.Value));
        return TypedResults.NoContent();
    }

    private static async Task<DemoStatusResponse> BuildStatusAsync(
        DemoOptions opts,
        DemoSandboxStore store,
        IServiceScopeFactory scopeFactory,
        DemoSandbox? sandbox,
        DateTimeOffset realNow,
        CancellationToken cancellationToken)
    {
        DemoClockResponse? clock = null;
        DemoEventsResponse? demoEvents = null;
        if (sandbox is not null)
        {
            await sandbox.Lock.WaitAsync(cancellationToken);
            try
            {
                DateTimeOffset virtualNow = sandbox.Clock.Advance(realNow);
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<SchedulerDatabaseSession>().UseSqlite(sandbox.Connection);
                using IDisposable clockOverride = RequestTimeProvider.BeginOverride(virtualNow);
                await DemoSimulation.AdvanceToAsync(scope.ServiceProvider, virtualNow, cancellationToken);
                await sandbox.EventDirector.AdvanceAsync(scope.ServiceProvider, sandbox.Clock, virtualNow, realNow, cancellationToken);

                clock = new DemoClockResponse
                {
                    VirtualNow = virtualNow,
                    Speed = sandbox.Clock.Speed,
                    SpeedMultiplier = sandbox.Clock.EffectiveMultiplier,
                    InteractionPaused = sandbox.Clock.InteractionPaused,
                    EventPaused = sandbox.Clock.EventPaused,
                    IsRunning = sandbox.Clock.IsRunning,
                    ServerTime = realNow.ToUniversalTime(),
                };
                demoEvents = sandbox.EventDirector.ToResponse();
            }
            finally
            {
                sandbox.Lock.Release();
            }
        }

        return new DemoStatusResponse
        {
            Enabled = opts.Enabled,
            Active = sandbox is not null,
            IdleTimeoutMinutes = Math.Max(1, opts.IdleTimeoutMinutes),
            MaxSessions = Math.Max(1, opts.MaxSessions),
            ExpiresAt = sandbox is null ? null : store.ExpiresAt(sandbox),
            Clock = clock,
            DemoEvents = demoEvents,
        };
    }

    private static void SetDemoCookie(HttpContext httpContext, string sandboxId, CookieSecurityOptions cookieSecurity)
    {
        httpContext.Response.Cookies.Append(DemoOptions.CookieName, sandboxId, CookieOptions(cookieSecurity));
    }

    private static CookieOptions CookieOptions(CookieSecurityOptions cookieSecurity) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = cookieSecurity.SecurePolicy == CookieSecurePolicy.Always,
        IsEssential = true,
        Path = "/",
    };
}
