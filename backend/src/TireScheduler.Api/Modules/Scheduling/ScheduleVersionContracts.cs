using System.ComponentModel.DataAnnotations;

namespace TireScheduler.Api.Modules.Scheduling;

public sealed record CreateScheduleVersionRequest
{
    [Required(AllowEmptyStrings = false)]
    [StringLength(ScheduleVersion.NameMaxLength)]
    public required string Name { get; init; }

    public string? SourceVersionId { get; init; }
}

public sealed record RenameScheduleVersionRequest
{
    [Required(AllowEmptyStrings = false)]
    [StringLength(ScheduleVersion.NameMaxLength)]
    public required string Name { get; init; }
}

public sealed record ScheduleVersionActionsResponse
{
    public required bool CanRename { get; init; }

    public required bool CanDelete { get; init; }
}

public sealed record ScheduleVersionResponse
{
    public required int Id { get; init; }

    public required string Name { get; init; }

    public required bool IsLive { get; init; }

    public required ScheduleVersionActionsResponse Actions { get; init; }

    internal static ScheduleVersionResponse From(ScheduleVersion version) => new()
    {
        Id = version.Id,
        Name = version.Name,
        IsLive = version.IsLive,
        Actions = new ScheduleVersionActionsResponse
        {
            CanRename = !version.IsLive,
            CanDelete = !version.IsLive,
        },
    };
}
