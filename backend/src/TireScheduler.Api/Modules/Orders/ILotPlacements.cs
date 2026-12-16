namespace TireScheduler.Api.Modules.Orders;

// Port, implemented by Scheduling: whether lots are placed, which decides if an order
// may still change its product or quantity or be deleted.
public interface ILotPlacements
{
    Task<bool> AnyPlacedInLiveVersionAsync(IReadOnlyCollection<int> lotIds, CancellationToken cancellationToken);

    // The one write port: cancelling an order removes the placements of its lots that
    // have not started, in every version, inside the cancel's open transaction.
    Task RemoveUnstartedAsync(IReadOnlyCollection<int> lotIds, CancellationToken cancellationToken);
}
