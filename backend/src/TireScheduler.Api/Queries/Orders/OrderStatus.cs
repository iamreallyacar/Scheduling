namespace TireScheduler.Api.Queries.Orders;

// Derived on every read, never stored.
public enum OrderStatus
{
    Pending,
    Scheduled,
    InProgress,
    Completed,
    Cancelled,
}
