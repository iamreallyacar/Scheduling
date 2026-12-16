namespace TireScheduler.Api.Modules.Orders;

// Port, implemented by Progress: whether lots have started, which decides if an order
// may still change, be cancelled or be deleted.
public interface ILotProgress
{
    // In Progress or Completed.
    Task<bool> AnyStartedAsync(IReadOnlyCollection<int> lotIds, CancellationToken cancellationToken);

    // Started and not completed.
    Task<bool> AnyInProgressAsync(IReadOnlyCollection<int> lotIds, CancellationToken cancellationToken);
}
