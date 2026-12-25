using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using TireScheduler.Api.Errors;
using TireScheduler.Api.Security;

namespace TireScheduler.Api.Demo;

public static class DemoSandboxExtensions
{
    public static IServiceCollection AddDemoSandbox(this IServiceCollection services)
    {
        services.AddOptions<DemoOptions>()
            .BindConfiguration(DemoOptions.SectionName)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<DemoOptions>, DemoOptionsValidator>();
        services.AddSingleton<DemoPlantTemplate>();
        services.AddSingleton<DemoSandboxStore>();
        services.AddSingleton<DemoApiHandler>();
        return services;
    }

    // Intercepts unauthenticated /api/v1/* requests when Demo:Enabled is true and a valid demo
    // sandbox cookie is present. Authenticated users always bypass this and hit PostgreSQL.
    public static IApplicationBuilder UseDemoSandbox(this IApplicationBuilder app) =>
        app.Use(async (HttpContext context, RequestDelegate next) =>
        {
            DemoOptions options = context.RequestServices.GetRequiredService<IOptions<DemoOptions>>().Value;
            if (!options.Enabled || context.User.Identity?.IsAuthenticated == true)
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

            // State-changing demo requests still enforce antiforgery tokens just like live sessions.
            if (!HttpMethods.IsGet(context.Request.Method)
                && !HttpMethods.IsHead(context.Request.Method)
                && !HttpMethods.IsOptions(context.Request.Method)
                && !HttpMethods.IsTrace(context.Request.Method)
                && !context.Request.Path.StartsWithSegments("/api/v1/demo")
                && !context.Request.Path.StartsWithSegments("/api/v1/auth")
                && !await context.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(context))
            {
                throw ApiProblemException.Rejected(
                    StatusCodes.Status400BadRequest,
                    ProblemCodes.AuthAntiforgery,
                    "The request is missing its security token. Reload the page and try again.");
            }

            DemoApiHandler handler = context.RequestServices.GetRequiredService<DemoApiHandler>();
            if (await handler.TryHandleAsync(context, sandbox))
            {
                return;
            }

            await next(context);
        });

    public static void MapDemoEndpoints(this RouteGroupBuilder api)
    {
        RouteGroupBuilder demo = api.MapGroup("/demo").WithTags("Demo");
        demo.MapGet("/status", GetStatus).WithName("GetDemoStatus").AllowAnonymous();
        demo.MapPost("/session", StartSession).WithName("StartDemoSession").AllowAnonymous();
        demo.MapPost("/reset", ResetSession).WithName("ResetDemoSession").AllowAnonymous();
        demo.MapPost("/exit", ExitSession).WithName("ExitDemoSession").AllowAnonymous();
        demo.MapPut("/clock", UpdateClock).WithName("UpdateDemoClock").AllowAnonymous();
        demo.MapPost("/conflicts/auto-reschedule", AutoRescheduleConflicts).WithName("AutoRescheduleDemoConflicts").AllowAnonymous();
        demo.MapPost("/conflicts/fix-manually", FixConflictsManually).WithName("FixDemoConflictsManually").AllowAnonymous();
    }

    private static Ok<DemoStatusResponse> GetStatus(
        HttpContext httpContext,
        IOptions<DemoOptions> options,
        DemoSandboxStore store,
        TimeProvider timeProvider)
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
        DemoSandbox? sandbox = httpContext.User.Identity?.IsAuthenticated == true ? null : store.TryGet(cookieId);
        return TypedResults.Ok(BuildStatus(opts, store, sandbox, timeProvider.GetUtcNow()));
    }

    private static Ok<DemoStatusResponse> StartSession(
        HttpContext httpContext,
        IOptions<DemoOptions> options,
        IOptions<CookieSecurityOptions> cookieSecurity,
        DemoSandboxStore store,
        TimeProvider timeProvider)
    {
        DemoOptions opts = options.Value;
        if (!opts.Enabled || httpContext.User.Identity?.IsAuthenticated == true)
        {
            throw ApiProblemException.NotFound("Demo mode is not enabled.");
        }

        httpContext.Request.Cookies.TryGetValue(DemoOptions.CookieName, out string? existingId);
        DemoSandbox sandbox = store.GetOrCreate(existingId, out _);
        SetDemoCookie(httpContext, sandbox.Id, cookieSecurity.Value);
        return TypedResults.Ok(BuildStatus(opts, store, sandbox, timeProvider.GetUtcNow()));
    }

    private static Ok<DemoStatusResponse> ResetSession(
        HttpContext httpContext,
        IOptions<DemoOptions> options,
        IOptions<CookieSecurityOptions> cookieSecurity,
        DemoSandboxStore store,
        TimeProvider timeProvider)
    {
        DemoOptions opts = options.Value;
        if (!opts.Enabled || httpContext.User.Identity?.IsAuthenticated == true)
        {
            throw ApiProblemException.NotFound("Demo mode is not enabled.");
        }

        httpContext.Request.Cookies.TryGetValue(DemoOptions.CookieName, out string? existingId);
        DemoSandbox sandbox = store.Reset(existingId, out _);
        SetDemoCookie(httpContext, sandbox.Id, cookieSecurity.Value);
        return TypedResults.Ok(BuildStatus(opts, store, sandbox, timeProvider.GetUtcNow()));
    }

    private static Ok<DemoStatusResponse> UpdateClock(
        HttpContext httpContext,
        UpdateDemoClockRequest request,
        IOptions<DemoOptions> options,
        DemoSandboxStore store,
        TimeProvider timeProvider)
    {
        DemoOptions opts = options.Value;
        if (!opts.Enabled)
        {
            throw ApiProblemException.NotFound("Demo mode is not enabled.");
        }

        if (httpContext.User.Identity?.IsAuthenticated == true)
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
        lock (sandbox.SyncRoot)
        {
            DemoState state = sandbox.State;
            // Advance & anchor the clock BEFORE clearing EventPaused so paused wall-clock time
            // is never multiplied by EffectiveMultiplier when toggling Auto-pilot on.
            DateTimeOffset virtualNow = state.Clock.Update(realNow, request.Speed, request.InteractionPaused);
            if (request.AutoPilot is { } autoPilot)
            {
                state.EventDirector.ClearEventPauseOnAutoPilotToggle(state, autoPilot, realNow);
            }

            DemoSimulation.AdvanceTo(state, virtualNow);
            state.EventDirector.Advance(state, virtualNow, realNow);
        }

        return TypedResults.Ok(BuildStatus(opts, store, sandbox, realNow));
    }

    private static Ok<DemoStatusResponse> AutoRescheduleConflicts(
        HttpContext httpContext,
        IOptions<DemoOptions> options,
        DemoSandboxStore store,
        TimeProvider timeProvider)
    {
        DemoOptions opts = options.Value;
        if (!opts.Enabled || httpContext.User.Identity?.IsAuthenticated == true)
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
        lock (sandbox.SyncRoot)
        {
            DemoState state = sandbox.State;
            DateTimeOffset virtualNow = state.AdvanceClock(realNow);
            state.EventDirector.AutoReschedule(state, virtualNow, resumeClock: true);
        }

        return TypedResults.Ok(BuildStatus(opts, store, sandbox, realNow));
    }

    private static Ok<DemoStatusResponse> FixConflictsManually(
        HttpContext httpContext,
        IOptions<DemoOptions> options,
        DemoSandboxStore store,
        TimeProvider timeProvider)
    {
        DemoOptions opts = options.Value;
        if (!opts.Enabled || httpContext.User.Identity?.IsAuthenticated == true)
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
        lock (sandbox.SyncRoot)
        {
            DemoState state = sandbox.State;
            state.EventDirector.DismissForManualFix(state);
        }

        return TypedResults.Ok(BuildStatus(opts, store, sandbox, realNow));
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

    private static DemoStatusResponse BuildStatus(DemoOptions opts, DemoSandboxStore store, DemoSandbox? sandbox, DateTimeOffset realNow)
    {
        DemoClockResponse? clock = null;
        DemoEventsResponse? demoEvents = null;
        if (sandbox is not null)
        {
            lock (sandbox.SyncRoot)
            {
                DemoState state = sandbox.State;
                DateTimeOffset virtualNow = state.AdvanceClock(realNow);
                clock = new DemoClockResponse
                {
                    VirtualNow = virtualNow,
                    Speed = state.Clock.Speed,
                    SpeedMultiplier = state.Clock.EffectiveMultiplier,
                    InteractionPaused = state.Clock.InteractionPaused,
                    EventPaused = state.Clock.EventPaused,
                    IsRunning = state.Clock.IsRunning,
                    ServerTime = realNow.ToUniversalTime(),
                };
                demoEvents = state.EventDirector.ToResponse();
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
