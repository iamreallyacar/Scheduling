using Microsoft.EntityFrameworkCore;
using TireScheduler.Api.Database;
using TireScheduler.Api.Errors;

namespace TireScheduler.Api.Modules.Scheduling;

// Manages schedule versions: listing live + scenarios, creating cloned scenarios, renaming, and deleting.
internal sealed class ScheduleVersionRegister(
    SchedulingDbContext context,
    ScheduleVersions versions,
    RequestTransaction requestTransaction)
{
    private static readonly Dictionary<string, string> FieldByUniqueIndex = new()
    {
        [SchedulingDbContext.ScheduleVersionNameIndex] = "name",
    };

    public async Task<IReadOnlyList<ScheduleVersionResponse>> ListAsync(CancellationToken cancellationToken)
    {
        List<ScheduleVersion> all = await context.ScheduleVersions
            .OrderByDescending(version => version.IsLive)
            .ThenBy(version => version.Name)
            .ToListAsync(cancellationToken);
        return [.. all.Select(ScheduleVersionResponse.From)];
    }

    public async Task<ScheduleVersionResponse> CreateAsync(CreateScheduleVersionRequest request, CancellationToken cancellationToken)
    {
        string name = TrimName(request.Name);
        string sourcePath = string.IsNullOrWhiteSpace(request.SourceVersionId)
            ? ScheduleVersionAlias.Live
            : request.SourceVersionId.Trim();
        int sourceVersionId = await versions.ResolveAsync(sourcePath, cancellationToken);

        await using OpenTransaction transaction = await requestTransaction.BeginAsync(context, cancellationToken);
        ScheduleVersion created = new() { Name = name, IsLive = false };
        context.ScheduleVersions.Add(created);
        await context.SaveChangesRejectingDuplicatesAsync(FieldByUniqueIndex, cancellationToken);

        List<Placement> sourcePlacements = await context.Placements
            .AsNoTracking()
            .Where(placement => placement.VersionId == sourceVersionId)
            .ToListAsync(cancellationToken);
        if (sourcePlacements.Count > 0)
        {
            context.Placements.AddRange(sourcePlacements.Select(placement => new Placement
            {
                VersionId = created.Id,
                LotId = placement.LotId,
                ResourceId = placement.ResourceId,
                PlannedStart = placement.PlannedStart,
                PlannedEnd = placement.PlannedEnd,
            }));
            await context.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return ScheduleVersionResponse.From(created);
    }

    public async Task<ScheduleVersionResponse> RenameAsync(string versionPath, RenameScheduleVersionRequest request, CancellationToken cancellationToken)
    {
        string name = TrimName(request.Name);
        ScheduleVersion version = await FindAsync(versionPath, cancellationToken);
        if (version.IsLive)
        {
            throw ApiProblemException.Rejected(
                StatusCodes.Status409Conflict,
                ProblemCodes.LiveVersionProtected,
                "The live schedule version cannot be renamed.");
        }

        version.Name = name;
        await context.SaveChangesRejectingDuplicatesAsync(FieldByUniqueIndex, cancellationToken);
        return ScheduleVersionResponse.From(version);
    }

    public async Task DeleteAsync(string versionPath, CancellationToken cancellationToken)
    {
        ScheduleVersion version = await FindAsync(versionPath, cancellationToken);
        if (version.IsLive)
        {
            throw ApiProblemException.Rejected(
                StatusCodes.Status409Conflict,
                ProblemCodes.LiveVersionProtected,
                "The live schedule version cannot be deleted.");
        }

        context.ScheduleVersions.Remove(version);
        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task<ScheduleVersion> FindAsync(string versionPath, CancellationToken cancellationToken)
    {
        int versionId = await versions.ResolveAsync(versionPath, cancellationToken);
        return await context.ScheduleVersions.SingleOrDefaultAsync(version => version.Id == versionId, cancellationToken)
            ?? throw ApiProblemException.NotFound("This schedule version");
    }

    private static string TrimName(string rawName)
    {
        string trimmed = rawName.Trim();
        if (trimmed.Length == 0)
        {
            throw ApiProblemException.ValidationFailed("name", "The name is required.");
        }

        return trimmed;
    }
}
