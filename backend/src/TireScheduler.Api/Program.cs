using TireScheduler.Api.Database;
using TireScheduler.Api.Demo;
using TireScheduler.Api.Errors;
using TireScheduler.Api.Health;
using TireScheduler.Api.Modules.Auth;
using TireScheduler.Api.Modules.MasterData;
using TireScheduler.Api.Modules.Orders;
using TireScheduler.Api.Modules.Progress;
using TireScheduler.Api.Modules.Scheduling;
using TireScheduler.Api.Queries;
using TireScheduler.Api.Security;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddSchedulerErrorHandling();
builder.Services.AddOpenApi();
// Server code reads "now" through TimeProvider (or RequestTimeProvider for demo virtual time).
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<RequestTimeProvider>();
builder.Services.AddSchedulerDatabase();
builder.Services.AddSchedulerHealthChecks();
builder.Services.AddAccessPolicies();
builder.Services.AddAntiforgeryProtection();
builder.Services.AddDemoSandbox();

builder.Services.AddAuthModule();
builder.Services.AddMasterDataModule();
builder.Services.AddOrdersModule();
builder.Services.AddSchedulingModule();
builder.Services.AddProgressModule();
builder.Services.AddQueries();

WebApplication app = builder.Build();

app.UseSchedulerErrorHandling();
// The built SPA is public, so its files are served before the fallback policy asks for a session.
// They are served before routing too: the static file middleware skips a path that matched an
// endpoint, and the SPA's catch-all route matches every path.
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseDemoSandbox();
app.UseAuthorization();
app.UseAntiforgeryValidation();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapSchedulerHealthEndpoints();
RouteGroupBuilder api = app.MapGroup("/api/v1").ValidateRequestBodies();
api.MapDemoEndpoints();
api.MapAuthEndpoints();
api.MapMasterDataEndpoints();
api.MapOrdersEndpoints();
api.MapSchedulingEndpoints();
api.MapProgressEndpoints();
api.MapQueriesEndpoints();

// Client-side routes answer with the app shell; an unknown /api route stays 404 and never gets
// the shell. Only reads are mapped, so a write to an unknown path stays 404 instead of
// reaching the anti-forgery check, and the endpoint is anonymous, like the files it answers with.
app.MapGet("/{*path}", ServeAppShellAsync)
    .WithMetadata(new ExcludeFromDescriptionAttribute())
    .AllowAnonymous();

await app.RunStartupStepsAsync();
await app.RunAsync();

static Task ServeAppShellAsync(HttpContext context)
{
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    IWebHostEnvironment environment = context.RequestServices.GetRequiredService<IWebHostEnvironment>();
    context.Response.ContentType = "text/html; charset=utf-8";
    return context.Response.SendFileAsync(Path.Combine(environment.WebRootPath, "index.html"));
}

// Makes the generated Program class visible to WebApplicationFactory in the API tests.
public partial class Program;
