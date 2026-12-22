using TireScheduler.Api.Security;

namespace TireScheduler.Api.Modules.Scheduling;

internal static class ScheduleVersionEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        RouteGroupBuilder versions = api.MapGroup("/versions").WithTags("Schedule");
        versions.MapGet("/", async (ScheduleVersionRegister register, CancellationToken cancellationToken) =>
                TypedResults.Ok(await register.ListAsync(cancellationToken)))
            .WithName("ListScheduleVersions")
            .RequireAuthorization(AccessPolicies.Read);
        versions.MapPost("/", async (CreateScheduleVersionRequest request, ScheduleVersionRegister register, CancellationToken cancellationToken) =>
            {
                ScheduleVersionResponse created = await register.CreateAsync(request, cancellationToken);
                return TypedResults.Created($"/api/v1/versions/{created.Id}", created);
            })
            .WithName("CreateScheduleVersion")
            .RequireAuthorization(AccessPolicies.Plan);
        versions.MapPut("/{versionId}", async (string versionId, RenameScheduleVersionRequest request, ScheduleVersionRegister register, CancellationToken cancellationToken) =>
                TypedResults.Ok(await register.RenameAsync(versionId, request, cancellationToken)))
            .WithName("RenameScheduleVersion")
            .RequireAuthorization(AccessPolicies.Plan);
        versions.MapDelete("/{versionId}", async (string versionId, ScheduleVersionRegister register, CancellationToken cancellationToken) =>
            {
                await register.DeleteAsync(versionId, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("DeleteScheduleVersion")
            .RequireAuthorization(AccessPolicies.Plan);
        versions.MapGet("/{versionId}/diff", async (string versionId, ScenarioDiffPublishService diffPublish, CancellationToken cancellationToken) =>
                TypedResults.Ok(await diffPublish.GetDiffAsync(versionId, cancellationToken)))
            .WithName("GetScheduleVersionDiff")
            .RequireAuthorization(AccessPolicies.Read);
        versions.MapPost("/{versionId}/publish", async (string versionId, PublishScheduleVersionRequest request, ScenarioDiffPublishService diffPublish, CancellationToken cancellationToken) =>
                TypedResults.Ok(await diffPublish.PublishAsync(versionId, request, cancellationToken)))
            .WithName("PublishScheduleVersion")
            .RequireAuthorization(AccessPolicies.Plan);
    }
}
