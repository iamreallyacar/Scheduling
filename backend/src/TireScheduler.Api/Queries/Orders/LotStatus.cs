namespace TireScheduler.Api.Queries.Orders;

// Derived on every read, never stored.
public enum LotStatus
{
    Unscheduled,
    Scheduled,
    InProgress,
    Completed,
    Cancelled,
}
